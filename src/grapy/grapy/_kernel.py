"""A notebook's process: runs the cells it is sent, one after another, in one namespace — ADR-385 §5.3.

``python -I`` over a session's directory, as a tool is run (``runner.py``), and behind the same fence, which goes up
before anything else happens — the thread that reads commands is started after it, because Landlock binds the threads made
later and not the ones already running.

It speaks JSON, one object to a line. In: ``{"do": "run", "run": id, "code": text, "count": n}``, ``{"do": "stop"}``,
``{"do": "complete", "run": id, "code": text, "at": n}`` and ``{"do": "answer", "ask": n, …}``. Out: ``ready``, ``out`` (one
notebook output, nbformat 4), ``done``, ``completed`` and ``ask`` — a question to the server, which holds the data. What a cell
prints goes out as an output and never as a line of its own, so printed JSON is not mistaken for the kernel's.
"""
from __future__ import annotations

import ast
import base64
import io
import json
import linecache
import os
import queue
import re
import signal
import sys
import threading
import time
import traceback

# What one cell may answer: past it the rest is counted and not sent.
TEXT_LIMIT = 256 * 1024
DATA_LIMIT = 8 * 1024 * 1024
NO_INPUT = "A cell here cannot ask for input. Write the value in the cell, or in a cell whose values a run may set."

_out = None
_sending = threading.Lock()
_jobs: "queue.Queue[dict]" = queue.Queue()
_answers: dict[int, dict] = {}
_answered = threading.Condition()
_asked = 0
_running: "_Cell | None" = None
_stopping = threading.Event()


def send(message: dict) -> None:
    line = json.dumps(message, default=str)
    with _sending:
        _out.write(line + "\n")
        _out.flush()


def ask(what: str, **about) -> dict:
    """Asks the server for something it holds, and waits. An answer that says why not is raised as it is worded."""
    global _asked
    with _answered:
        _asked += 1
        number = _asked
    send({"ev": "ask", "ask": number, "what": what, **about})
    with _answered:
        while number not in _answers:
            # A short wait and not an endless one: on Windows a lock is not woken by an interrupt.
            _answered.wait(0.25)
        answer = _answers.pop(number)
    if answer.get("why"):
        raise RuntimeError(answer["why"])
    return answer


class _Cell:
    """One cell while it runs: its outputs, and how much of them has gone."""

    def __init__(self, run: str):
        self.run = run
        self.text = 0
        self.data = 0
        self.cut = False

    def put(self, output: dict) -> None:
        if output["output_type"] == "stream":
            self.text += len(output["text"])
            if self.text > TEXT_LIMIT:
                if not self.cut:
                    self.cut = True
                    send({"ev": "out", "run": self.run, "output": {"output_type": "stream", "name": "stderr",
                          "text": f"\n[What this cell printed past {TEXT_LIMIT // 1024} KB is not shown.]\n"}})
                return
        else:
            sys.stdout.flush()
            sys.stderr.flush()
            size = len(json.dumps(output.get("data", output), default=str))
            self.data += size
            if self.data > DATA_LIMIT:
                output = {"output_type": "stream", "name": "stderr",
                          "text": f"\n[An output of {size // 1024:,} KB is not shown: a cell answers {DATA_LIMIT // (1024 * 1024)} MB.]\n"}
        send({"ev": "out", "run": self.run, "output": output})


class _Printed(io.TextIOBase):
    """``sys.stdout`` or ``sys.stderr`` of a cell: sent on in pieces, not a character at a time."""

    encoding = "utf-8"

    def __init__(self, name: str):
        self._name = name
        self._held: list[str] = []
        self._size = 0
        self._since = 0.0

    def writable(self) -> bool:
        return True

    def write(self, text) -> int:
        text = str(text)
        # What the other of the two holds was written before this, and is shown before it.
        for other in (sys.stdout, sys.stderr):
            if other is not self and isinstance(other, _Printed):
                other.flush()
        if not self._held:
            self._since = time.monotonic()
        self._held.append(text)
        self._size += len(text)
        if self._size > 8192 or time.monotonic() - self._since > 0.2:
            self.flush()
        return len(text)

    def flush(self) -> None:
        if self._held:
            text, self._held, self._size = "".join(self._held), [], 0
            if _running is not None:
                _running.put({"output_type": "stream", "name": self._name, "text": text})


# ------------------------------------------------------------------------------------------------ what a value looks like

def _bundle(value) -> tuple[dict, dict]:
    """A value as a notebook keeps it: every form it can give, plain text always."""
    data: dict = {}
    if hasattr(value, "_repr_mimebundle_"):
        try:
            given = value._repr_mimebundle_()
            data.update(given[0] if isinstance(given, tuple) else given or {})
        except Exception:  # A form that cannot be made is left out; the plain one stays.
            pass
    for method, kind in (("_repr_html_", "text/html"), ("_repr_svg_", "image/svg+xml"), ("_repr_png_", "image/png"),
                         ("_repr_jpeg_", "image/jpeg"), ("_repr_markdown_", "text/markdown"), ("_repr_latex_", "text/latex")):
        if kind in data or isinstance(value, type) or not hasattr(value, method):
            continue
        try:
            made = getattr(value, method)()
        except Exception:
            continue
        if isinstance(made, tuple):
            made = made[0]
        if made is not None:
            data[kind] = base64.b64encode(made).decode("ascii") if isinstance(made, (bytes, bytearray)) else str(made)
    if type(value).__name__ == "Figure" and hasattr(value, "savefig") and "image/png" not in data:
        data["image/png"] = _picture(value)
    if "text/plain" not in data:
        try:
            data["text/plain"] = repr(value)
        except Exception as failed:
            data["text/plain"] = f"<{type(value).__name__}, whose repr failed: {failed}>"
    return data, {}


def _picture(figure) -> str:
    held = io.BytesIO()
    figure.savefig(held, format="png", bbox_inches="tight", dpi=110)
    return base64.b64encode(held.getvalue()).decode("ascii")


def display(*values, **_ignored) -> None:
    """Shows a value under the cell, in the richest form it has."""
    sys.stdout.flush()
    for value in values:
        data, metadata = _bundle(value)
        _running.put({"output_type": "display_data", "data": data, "metadata": metadata})


def _figures() -> None:
    """What matplotlib has drawn and nobody closed, shown and closed — as an inline backend does at a cell's end."""
    drawn = sys.modules.get("matplotlib.pyplot")
    if drawn is None:
        return
    for number in drawn.get_fignums():
        figure = drawn.figure(number)
        if figure.get_axes():
            _running.put({"output_type": "display_data", "metadata": {},
                          "data": {"image/png": _picture(figure), "text/plain": repr(figure)}})
    drawn.close("all")


# ------------------------------------------------------------------------------------------------------- running a cell

class NotHere(Exception):
    """Something other notebooks have and this one does not, said in a sentence."""


_MAGIC = re.compile(r"^(\s*)([%!])(.*)$")


def _prepared(code: str) -> tuple[str, bool]:
    """The cell without its magics: those that change nothing here go, ``time`` is honoured, the rest are refused by name."""
    lines = code.split("\n")
    timed = False
    first = next((i for i, line in enumerate(lines) if line.strip()), None)
    if first is not None and lines[first].lstrip().startswith("%%"):
        name = lines[first].strip()[2:].split(" ")[0]
        if name not in ("time", "capture"):
            raise NotHere(f"%%{name} is not run here. A cell is Python.")
        timed = name == "time"
        lines[first] = ""
    if not any(_MAGIC.match(line) for line in lines):
        return "\n".join(lines), timed
    try:
        # A line may begin with % and be Python: the rest of a sum written over two lines.
        ast.parse("\n".join(lines))
        return "\n".join(lines), timed
    except SyntaxError:
        pass
    for i, line in enumerate(lines):
        found = _MAGIC.match(line)
        if not found:
            continue
        space, kind, rest = found.groups()
        name = rest.split(" ")[0]
        if kind == "!" or name in ("pip", "conda", "sh", "bash"):
            if "install" in rest:
                raise NotHere("Packages are not installed from a notebook: every notebook here has the same ones, fixed when the "
                              "server was built. help('modules') lists them.")
            raise NotHere("A notebook here starts no other program.")
        if name in ("matplotlib", "config", "load_ext", "autoreload", "precision"):
            lines[i] = f"{space}pass"
        elif name == "time":
            timed = True
            lines[i] = space + rest[4:].strip()
        else:
            raise NotHere(f"%{name} is not run here. Write it as Python.")
    return "\n".join(lines), timed


def _run(job: dict, space: dict) -> None:
    global _running
    _running = cell = _Cell(job["run"])
    count = int(job.get("count") or 0)
    name = f"<cell {job.get('name') or count}>"
    status = "ok"
    began = time.perf_counter()
    try:
        code, timed = _prepared(job["code"])
        linecache.cache[name] = (len(code), None, [line + "\n" for line in code.split("\n")], name)
        tree = ast.parse(code, name)
        last = None
        # A cell that ends with a semicolon shows no value, as in every notebook.
        if tree.body and isinstance(tree.body[-1], ast.Expr) and not code.rstrip().endswith(";"):
            last = ast.Expression(tree.body.pop().value)
        if tree.body:
            exec(compile(tree, name, "exec"), space)
        if last is not None:
            value = eval(compile(last, name, "eval"), space)
            if value is not None:
                space["_"] = value
                sys.stdout.flush()
                data, metadata = _bundle(value)
                cell.put({"output_type": "execute_result", "execution_count": count, "data": data, "metadata": metadata})
        if timed:
            print(f"Wall time: {time.perf_counter() - began:.3g} s")
        _figures()
    except BaseException as failed:
        status = "error"
        sys.stdout.flush()
        sys.stderr.flush()
        if isinstance(failed, NotHere):
            cell.put({"output_type": "error", "ename": "Not run", "evalue": str(failed), "traceback": [str(failed)]})
        elif isinstance(failed, EOFError) and str(failed) == "EOF when reading a line":
            cell.put({"output_type": "error", "ename": "Not run", "evalue": NO_INPUT, "traceback": [NO_INPUT]})
        elif isinstance(failed, KeyboardInterrupt):
            status = "stopped"
            cell.put({"output_type": "error", "ename": "Stopped", "evalue": "", "traceback": ["The cell was stopped."]})
        else:
            # From the cell on: the kernel's own frames say nothing to whoever wrote the cell.
            at = failed.__traceback__
            while at is not None and not at.tb_frame.f_code.co_filename.startswith("<cell "):
                at = at.tb_next
            text = "".join(traceback.format_exception(type(failed), failed, at))
            cell.put({"output_type": "error", "ename": type(failed).__name__, "evalue": str(failed)[:4000],
                      "traceback": text[-16000:].split("\n")})
    finally:
        sys.stdout.flush()
        sys.stderr.flush()
        _running = None
        send({"ev": "done", "run": job["run"], "status": status, "count": count, "seconds": round(time.perf_counter() - began, 3)})


def _complete(job: dict, space: dict) -> None:
    """What the name before the cursor may go on as."""
    import rlcompleter

    before = job["code"][: int(job["at"])]
    word = re.search(r"[A-Za-z_][\w.]*$", before)
    found: list[str] = []
    if word:
        finder = rlcompleter.Completer(space)
        try:
            for i in range(200):
                one = finder.complete(word.group(), i)
                if one is None:
                    break
                found.append(one.rstrip("()").rstrip())
        except Exception:  # A property that raises while it is looked at offers nothing.
            pass
    names = sorted({f for f in found if "._" not in f or "._" in (word.group() if word else "")})
    send({"ev": "completed", "run": job["run"], "from": word.start() if word else int(job["at"]), "names": names[:80]})


def _listen() -> None:
    main = threading.main_thread().ident
    for line in sys.__stdin__:
        try:
            job = json.loads(line)
        except ValueError:
            continue
        do = job.get("do")
        if do == "answer":
            with _answered:
                _answers[int(job["ask"])] = job
                _answered.notify_all()
        elif do == "stop":
            if _running is not None:
                if hasattr(signal, "pthread_kill"):
                    signal.pthread_kill(main, signal.SIGINT)
                else:
                    # The C library's own signal and not `_thread.interrupt_main`: only the first wakes a long `time.sleep`.
                    signal.raise_signal(signal.SIGINT)
        else:
            _jobs.put(job)
    # The server closed the pipe: the session is over, whatever the cell is doing.
    os._exit(0)


def main(directory: str) -> int:
    global _out
    directory = os.path.abspath(directory)
    with open(os.path.join(directory, "run.json"), encoding="utf-8") as read:
        limits = json.load(read).get("limits", {})

    # The line to the server is a copy of standard output; standard output itself then leads nowhere, so what a library
    # writes there without Python's knowledge does not break into it.
    _out = os.fdopen(os.dup(1), "w", encoding="utf-8", newline="\n")
    os.dup2(os.open(os.devnull, os.O_WRONLY), 1)

    # Imported before the fence, as a tool's runner does; matplotlib keeps its font list in the session's directory.
    os.environ["MPLCONFIGDIR"] = directory
    os.environ["MPLBACKEND"] = "Agg"
    import grapy
    from grapy import _notebook

    fenced = None
    if os.environ.get("GRAPY_UNFENCED") != "1":
        try:
            from grapy import fence

            fenced = fence.up(directory, int(limits.get("memory", 2 << 30)), int(limits.get("cpu", 3600)),
                              int(limits.get("file", 1 << 30)), int(limits.get("processes", 1024)))
        except (ImportError, RuntimeError) as refused:
            send({"ev": "refused", "why": f"The notebook was not started: {refused}."})
            return 3

    os.chdir(directory)
    grapy.env.workspace = directory
    grapy.env.scratchWorkspace = directory
    _notebook.connect(ask, display, directory)
    sys.modules["graticula"] = _notebook.module()
    sys.stdout, sys.stderr = _Printed("stdout"), _Printed("stderr")
    sys.stdin = io.StringIO("")
    space: dict = {"__name__": "__main__", "__builtins__": __builtins__, "display": display}

    threading.Thread(target=_listen, daemon=True).start()
    send({"ev": "ready", "python": sys.version.split(" ")[0], "fence": fenced})

    while True:
        try:
            job = _jobs.get(timeout=1)
        except queue.Empty:
            continue
        except KeyboardInterrupt:
            continue
        try:
            (_complete if job["do"] == "complete" else _run)(job, space)
        except KeyboardInterrupt:
            # A stop that came just as the cell ended.
            continue
