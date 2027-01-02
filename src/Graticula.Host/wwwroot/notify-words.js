/* What a notification says, as the page of them writes it: the sentence, and the item it belongs to — ADR-400 §5.3. */
(root => {
  "use strict";
  const apart = text => `\u2068${text ?? ""}\u2069`;

  /** A sentence of `say`, which translates a pattern and fills it. `many` writes a number for the reader. */
  function sentence(n, say, many = String) {
    const d = n.data || {};
    switch (n.kind) {
      case "task": return d.many ? say("{0} tasks wait for you in {1}", many(d.many), apart(d.job)) : say("{0} waits for you in {1}", apart(d.step), apart(d.job));
      case "failed": return say("{0} failed in {1}", apart(d.step), apart(d.job));
      case "alert": return n.count > 1 ? say("{0}: {1} alerts, the latest for {2}", apart(d.alert), many(n.count), apart(d.track)) : say("{0}: alert for {1}", apart(d.alert), apart(d.track));
      case "records": return n.count > 1 ? say("{0} new records", many(n.count)) : say("A new record");
      case "comment": return n.count > 1 ? say("{0} new comments, the latest from {1}", many(n.count), apart(d.who)) : say("{0} commented", apart(d.who));
      case "report": return say(!d.failed ? "{0} was made" : d.failed === "partly" ? "Part of {0} could not be read" : "{0} could not be made", apart(d.item));
      default: return d.item || "";
    }
  }

  /** The kinds in the words of the choice. */
  const KINDS = {
    task: ["Work that waits for you", "A step of a job was given to you or to your group."],
    failed: ["Jobs that stopped", "The server could not do a step of a job that is yours."],
    alert: ["Alerts of streams you follow", "A rule of the stream was met."],
    records: ["New records in layers and forms you follow", "Somebody else added records."],
    comment: ["Comments", "On your own items and on those you follow."],
    report: ["Reports", "One that is sent to you was made, or one of your own could not be."],
  };

  const made = { sentence, KINDS };
  if (typeof module === "object" && module.exports) module.exports = made; else root.GraticulaNotify = made;
})(typeof window !== "undefined" ? window : globalThis);
