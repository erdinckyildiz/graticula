"""ADR-302 condition 3 on the showcase: Graticula.Report.Pdf over each filled template inside the running server's
container, started as the server starts it (ReportPdf.cs: 1 GiB heap limit, workstation GC, HOME at the report fonts),
its peak resident set read from the host's /proc every 20 ms. Standard library only. Prints numbers only.

usage: python3 engine_templates_container.py <container> <dir in the container holding *-merged.docx> <names file>"""
import json, os, subprocess, sys, time

container, folder, names_file = sys.argv[1:4]
names = [n.strip() for n in open(names_file) if n.strip()]


def engines():
    found = []
    for pid in os.listdir("/proc"):
        if not pid.isdigit():
            continue
        try:
            with open(f"/proc/{pid}/cmdline", "rb") as f:
                cmd = f.read().replace(b"\0", b" ")
        except OSError:
            continue
        if b"Graticula.Report.Pdf.dll" in cmd and b"docker" not in cmd:
            found.append(pid)
    return found


def peak_of(pid):
    try:
        with open(f"/proc/{pid}/status") as f:
            fields = dict(line.split(":", 1) for line in f if ":" in line)
        return max(int(fields.get("VmHWM", "0 kB").split()[0]), int(fields.get("VmRSS", "0 kB").split()[0])) * 1024
    except OSError:
        return 0


for name in names:
    source = f"{folder}/{name}"
    target = f"{folder}/out/{name[:-5]}.pdf"
    subprocess.run(["docker", "exec", container, "sh", "-c", f"mkdir -p {folder}/out && rm -f {target}"], check=True)
    started = time.perf_counter()
    child = subprocess.Popen(
        ["docker", "exec", "-i", "-u", "gisserver",
         "-e", "DOTNET_GCHeapHardLimit=40000000", "-e", "DOTNET_gcServer=0", "-e", "DOTNET_gcConcurrent=0",
         "-e", "HOME=/opt/graticula/report-fonts",
         container, "dotnet", "/app/reportpdf/Graticula.Report.Pdf.dll"],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    child.stdin.write(json.dumps({"input": source, "output": target}) + "\n")
    child.stdin.flush()
    peak = 0
    while child.poll() is None:
        for pid in engines():
            peak = max(peak, peak_of(pid))
        time.sleep(0.02)
    took = time.perf_counter() - started
    lines = child.stdout.read().strip().splitlines()
    answer = lines[-1] if lines else "(no answer) " + child.stderr.read().strip()[-120:]
    size = subprocess.run(["docker", "exec", container, "sh", "-c", f"stat -c %s {target} 2>/dev/null || echo 0"],
                          capture_output=True, text=True).stdout.strip()
    print(f"{name[:8]} {took:6.2f}s peak {peak / 1e6:5.0f} MB pdf {int(size) / 1e6:5.2f} MB {answer[:80]}", flush=True)
