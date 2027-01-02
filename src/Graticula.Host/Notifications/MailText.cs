using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Graticula.Core.Markup;

namespace Graticula.Host.Notifications;

/// <summary>What mail says, in the languages Studio has — ADR-400 §5.4. A mail is written on the server, where the page's words are not.</summary>
internal static class MailText
{
    private sealed record Words(
        string Hello, string ResetSubject, string ResetBody, string ResetButton, string InviteSubject, string InviteBody, string InviteButton,
        string VerifySubject, string VerifyBody, string VerifyButton, string TestSubject, string TestBody, string ManySubject, string ManyBody, string Open, string All, string More,
        string Footer, string Link, string Task, string Failed, string Alert, string Records, string Comment, string Alerts, string Comments, string Tasks,
        string Attached, string AttachedOne, string TooLarge, string OpenReport, string ReportFooter, string ReportAnswer, string ReportAsk, string Report, string ReportFailed, string ReportPartly);

    private static readonly Dictionary<string, Words> Languages = new(StringComparer.Ordinal)
    {
        ["en"] = new(
            "Hello {0},", "Choose a new password",
            "A new password was asked for your account {0} at {1}. The link works once, for one hour. If you did not ask for it, do nothing: your password stays as it is.",
            "Choose a new password", "Your account at {0}", "An account was made for you at {1}. Your user name is {0}. Choose a password to begin. The link works once, for 7 days.",
            "Choose a password", "Confirm your e-mail address",
            "Confirm that this address is yours, so that {1} can send you mail. The link works once, for one day. If you do not know the account {0}, do nothing.",
            "Confirm the address", "Test mail from {0}", "This server can send mail.", "{0}: {1} notifications", "This is new for you at {0}.", "Open {0}", "See all notifications", "and {0} more",
            "To get fewer of these, choose what you are told about on the notifications page.", "If the button does not work, copy this address:",
            "“{0}” waits for you in {1}", "“{0}” failed in {1}", "Alert “{0}”: {1}", "New records in {1}: {0}", "{0} commented on {1}", "Alert “{0}”: {1} alerts, the latest for {2}", "{1} new comments on {0}, the latest from {2}", "{0} tasks wait for you in {1}",
            "The report is attached: a PDF of {0} pages.", "The report is attached: a PDF of one page.", "The report is too large for an e-mail: {0} MB.", "Open the report", "{0} sends you this report. You can turn reports off in Studio, under Notifications.", "{0} sends you this report. To get it no more, answer this e-mail.", "{0} sends you this report. To get it no more, ask them.", "{0} was made", "{0} could not be made", "Part of {0} could not be read"),
        ["tr"] = new(
            "Merhaba {0},", "Yeni parola seçin",
            "{1} üzerindeki {0} hesabınız için yeni parola istendi. Bağlantı bir kez ve bir saat boyunca çalışır. Bunu siz istemediyseniz bir şey yapmayın; parolanız olduğu gibi kalır.",
            "Yeni parola seç", "{0} hesabınız", "{1} üzerinde size bir hesap açıldı. Kullanıcı adınız {0}. Başlamak için bir parola seçin. Bağlantı bir kez ve 7 gün boyunca çalışır.",
            "Parola seç", "E-posta adresinizi doğrulayın",
            "{1} size e-posta gönderebilsin diye bu adresin sizin olduğunu doğrulayın. Bağlantı bir kez ve bir gün boyunca çalışır. {0} hesabını tanımıyorsanız bir şey yapmayın.",
            "Adresi doğrula", "{0} deneme e-postası", "Bu sunucu e-posta gönderebiliyor.", "{0}: {1} bildirim", "{0} üzerinde sizi bekleyen yenilikler var.", "{0} sayfasını aç", "Bütün bildirimleri gör", "ve {0} tane daha",
            "Daha az e-posta almak için bildirimler sayfasında neler için haber alacağınızı seçin.", "Düğme çalışmazsa bu adresi kopyalayın:",
            "“{0}” adımı sizi bekliyor: {1}", "“{0}” adımı yapılamadı: {1}", "“{0}” uyarısı: {1}", "{1}: {0} yeni kayıt", "{0}, {1} öğesine yorum yazdı", "“{0}” uyarısı: {1} uyarı, sonuncusu {2}", "{0} öğesine {1} yeni yorum, sonuncusu {2}", "{1}: {0} görev sizi bekliyor",
            "Rapor ekte: {0} sayfalık bir PDF.", "Rapor ekte: tek sayfalık bir PDF.", "Rapor e-postayla gönderilemeyecek kadar büyük: {0} MB.", "Raporu aç", "Bu raporu size gönderen: {0}. Raporları Studio'da, Bildirimler'den kapatabilirsiniz.", "Bu raporu size gönderen: {0}. Artık almak istemiyorsanız bu e-postayı yanıtlayın.", "Bu raporu size gönderen: {0}. Artık almak istemiyorsanız ona bildirin.", "{0} hazırlandı", "{0} hazırlanamadı", "{0} raporunun bir bölümü okunamadı"),
        ["de"] = new(
            "Guten Tag {0},", "Neues Passwort wählen",
            "Für Ihr Konto {0} bei {1} wurde ein neues Passwort angefordert. Der Link funktioniert einmal und eine Stunde lang. Wenn Sie das nicht waren, tun Sie nichts: Ihr Passwort bleibt, wie es ist.",
            "Neues Passwort wählen", "Ihr Konto bei {0}", "Bei {1} wurde ein Konto für Sie angelegt. Ihr Benutzername ist {0}. Wählen Sie zum Start ein Passwort. Der Link funktioniert einmal und 7 Tage lang.",
            "Passwort wählen", "E-Mail-Adresse bestätigen",
            "Bestätigen Sie, dass diese Adresse Ihnen gehört, damit {1} Ihnen E-Mails senden kann. Der Link funktioniert einmal und einen Tag lang. Wenn Sie das Konto {0} nicht kennen, tun Sie nichts.",
            "Adresse bestätigen", "Test-E-Mail von {0}", "Dieser Server kann E-Mails senden.", "{0}: {1} Benachrichtigungen", "Das ist neu für Sie bei {0}.", "{0} öffnen", "Alle Benachrichtigungen ansehen", "und {0} weitere",
            "Auf der Seite der Benachrichtigungen wählen Sie, worüber Sie informiert werden.", "Wenn die Schaltfläche nicht funktioniert, kopieren Sie diese Adresse:",
            "„{0}“ wartet auf Sie in {1}", "„{0}“ ist fehlgeschlagen in {1}", "Warnung „{0}“: {1}", "Neue Datensätze in {1}: {0}", "{0} hat {1} kommentiert", "Warnung „{0}“: {1} Warnungen, die letzte für {2}", "{1} neue Kommentare zu {0}, der letzte von {2}", "{0} Aufgaben warten auf Sie in {1}",
            "Der Bericht ist angehängt: ein PDF mit {0} Seiten.", "Der Bericht ist angehängt: ein PDF mit einer Seite.", "Der Bericht ist für eine E-Mail zu groß: {0} MB.", "Bericht öffnen", "Diesen Bericht sendet Ihnen {0}. Sie können Berichte in Studio unter Benachrichtigungen abstellen.", "Diesen Bericht sendet Ihnen {0}. Wenn Sie ihn nicht mehr erhalten möchten, antworten Sie auf diese E-Mail.", "Diesen Bericht sendet Ihnen {0}. Wenn Sie ihn nicht mehr erhalten möchten, wenden Sie sich dorthin.", "{0} wurde erstellt", "{0} konnte nicht erstellt werden", "Ein Teil von {0} konnte nicht gelesen werden"),
        ["es"] = new(
            "Hola {0}:", "Elija una contraseña nueva",
            "Se pidió una contraseña nueva para su cuenta {0} en {1}. El enlace funciona una vez, durante una hora. Si no la pidió usted, no haga nada: su contraseña sigue igual.",
            "Elegir una contraseña nueva", "Su cuenta en {0}", "Se creó una cuenta para usted en {1}. Su nombre de usuario es {0}. Elija una contraseña para empezar. El enlace funciona una vez, durante 7 días.",
            "Elegir una contraseña", "Confirme su dirección de correo",
            "Confirme que esta dirección es suya para que {1} pueda enviarle correo. El enlace funciona una vez, durante un día. Si no conoce la cuenta {0}, no haga nada.",
            "Confirmar la dirección", "Correo de prueba de {0}", "Este servidor puede enviar correo.", "{0}: {1} notificaciones", "Esto es nuevo para usted en {0}.", "Abrir {0}", "Ver todas las notificaciones", "y {0} más",
            "Para recibir menos, elija de qué se le avisa en la página de notificaciones.", "Si el botón no funciona, copie esta dirección:",
            "«{0}» le espera en {1}", "«{0}» falló en {1}", "Alerta «{0}»: {1}", "Registros nuevos en {1}: {0}", "{0} comentó en {1}", "Alerta «{0}»: {1} alertas, la última de {2}", "{1} comentarios nuevos en {0}, el último de {2}", "{0} tareas le esperan en {1}",
            "El informe va adjunto: un PDF de {0} páginas.", "El informe va adjunto: un PDF de una página.", "El informe es demasiado grande para un correo: {0} MB.", "Abrir el informe", "{0} le envía este informe. Puede desactivar los informes en Studio, en Notificaciones.", "{0} le envía este informe. Para dejar de recibirlo, responda a este correo.", "{0} le envía este informe. Para dejar de recibirlo, pídaselo.", "Se elaboró {0}", "No se pudo elaborar {0}", "No se pudo leer una parte de {0}"),
        ["hi"] = new(
            "नमस्ते {0},", "नया पासवर्ड चुनें",
            "{1} पर आपके खाते {0} के लिए नया पासवर्ड माँगा गया है। लिंक एक बार और एक घंटे तक काम करता है। यदि आपने यह नहीं माँगा, तो कुछ न करें; आपका पासवर्ड वही रहेगा।",
            "नया पासवर्ड चुनें", "{0} पर आपका खाता", "{1} पर आपके लिए एक खाता बनाया गया है। आपका उपयोगकर्ता नाम {0} है। शुरू करने के लिए पासवर्ड चुनें। लिंक एक बार और 7 दिन तक काम करता है।",
            "पासवर्ड चुनें", "अपना ई-मेल पता सत्यापित करें",
            "पुष्टि करें कि यह पता आपका है, ताकि {1} आपको ई-मेल भेज सके। लिंक एक बार और एक दिन तक काम करता है। यदि आप खाता {0} नहीं पहचानते, तो कुछ न करें।",
            "पता सत्यापित करें", "{0} से परीक्षण ई-मेल", "यह सर्वर ई-मेल भेज सकता है।", "{0}: {1} सूचनाएँ", "{0} पर आपके लिए यह नया है।", "{0} खोलें", "सभी सूचनाएँ देखें", "और {0} अन्य",
            "कम ई-मेल पाने के लिए सूचनाओं के पेज पर चुनें कि आपको किस बारे में बताया जाए।", "यदि बटन काम न करे, तो यह पता कॉपी करें:",
            "“{0}” {1} में आपकी प्रतीक्षा कर रहा है", "“{0}” {1} में विफल रहा", "चेतावनी “{0}”: {1}", "{1} में नए रिकॉर्ड: {0}", "{0} ने {1} पर टिप्पणी की", "चेतावनी “{0}”: {1} चेतावनियाँ, नवीनतम {2}", "{0} पर {1} नई टिप्पणियाँ, नवीनतम {2} की", "{1} में {0} कार्य आपकी प्रतीक्षा कर रहे हैं",
            "रिपोर्ट संलग्न है: {0} पृष्ठों की PDF।", "रिपोर्ट संलग्न है: एक पृष्ठ की PDF।", "रिपोर्ट ई-मेल के लिए बहुत बड़ी है: {0} MB।", "रिपोर्ट खोलें", "यह रिपोर्ट आपको {0} भेजते हैं। आप Studio में सूचनाओं के अंतर्गत रिपोर्टें बंद कर सकते हैं।", "यह रिपोर्ट आपको {0} भेजते हैं। इसे आगे न पाने के लिए इस ई-मेल का उत्तर दें।", "यह रिपोर्ट आपको {0} भेजते हैं। इसे आगे न पाने के लिए उनसे कहें।", "{0} बन गई", "{0} नहीं बन सकी", "{0} का एक भाग पढ़ा नहीं जा सका"),
        ["ar"] = new(
            "مرحبًا {0}،", "اختر كلمة مرور جديدة",
            "طُلبت كلمة مرور جديدة لحسابك {0} في {1}. يعمل الرابط مرة واحدة ولمدة ساعة. إن لم تطلبها أنت فلا تفعل شيئًا؛ تبقى كلمة مرورك كما هي.",
            "اختيار كلمة مرور جديدة", "حسابك في {0}", "أُنشئ لك حساب في {1}. اسم المستخدم هو {0}. اختر كلمة مرور للبدء. يعمل الرابط مرة واحدة ولمدة 7 أيام.",
            "اختيار كلمة مرور", "أكّد عنوان بريدك الإلكتروني",
            "أكّد أن هذا العنوان لك كي يستطيع {1} إرسال البريد إليك. يعمل الرابط مرة واحدة ولمدة يوم. إن كنت لا تعرف الحساب {0} فلا تفعل شيئًا.",
            "تأكيد العنوان", "بريد تجريبي من {0}", "يستطيع هذا الخادم إرسال البريد.", "{0}: {1} من الإشعارات", "هذا جديد لك في {0}.", "فتح {0}", "عرض كل الإشعارات", "و{0} غيرها",
            "لتلقي عدد أقل، اختر في صفحة الإشعارات ما تريد أن تُبلَّغ به.", "إن لم يعمل الزر فانسخ هذا العنوان:",
            "خطوة «{0}» في انتظارك في {1}", "فشلت خطوة «{0}» في {1}", "تنبيه «{0}»: {1}", "سجلات جديدة في {1}: {0}", "علّق {0} على {1}", "تنبيه «{0}»: {1} من التنبيهات، آخرها {2}", "{1} من التعليقات الجديدة على {0}، آخرها من {2}", "مهام في انتظارك في {1}: {0}",
            "التقرير مرفق: ملف PDF من {0} صفحات.", "التقرير مرفق: ملف PDF من صفحة واحدة.", "التقرير أكبر من أن يُرسل بالبريد الإلكتروني: {0} ميغابايت.", "فتح التقرير", "يرسل إليك {0} هذا التقرير. يمكنك إيقاف التقارير في Studio ضمن الإشعارات.", "يرسل إليك {0} هذا التقرير. لإيقاف وصوله إليك، رد على هذه الرسالة.", "يرسل إليك {0} هذا التقرير. لإيقاف وصوله إليك، اطلب ذلك منه.", "أُعد {0}", "تعذر إعداد {0}", "تعذرت قراءة جزء من {0}"),
    };

    private static Words In(string? language) => Languages.GetValueOrDefault(language ?? "en") ?? Languages["en"];

    private static string Fill(string text, params object[] values) => string.Format(CultureInfo.InvariantCulture, text, values);

    /// <summary>A name inside a sentence, kept from the direction of the words around it.</summary>
    private static string Apart(string? text) => $"\u2068{text}\u2069";

    private static string Value(JsonObject data, string name) => data[name] is JsonValue value ? value.ToString() : string.Empty;

    /// <summary>What a notification says, as a sentence.</summary>
    public static string Sentence(string? language, Notification what)
    {
        Words w = In(language);
        string item = Apart(Value(what.Data, "item"));

        return what.Kind switch
        {
            NotificationKinds.Task when what.Data["many"] is { } many => Fill(w.Tasks, many.ToString(), Apart(Value(what.Data, "job"))),
            NotificationKinds.Task => Fill(w.Task, Apart(Value(what.Data, "step")), Apart(Value(what.Data, "job"))),
            NotificationKinds.Failed => Fill(w.Failed, Apart(Value(what.Data, "step")), Apart(Value(what.Data, "job"))),
            NotificationKinds.Alert when what.Count > 1 => Fill(w.Alerts, Apart(Value(what.Data, "alert")), what.Count, Apart(Value(what.Data, "track"))),
            NotificationKinds.Alert => Fill(w.Alert, Apart(Value(what.Data, "alert")), Apart(Value(what.Data, "track"))),
            NotificationKinds.Records => Fill(w.Records, what.Count, item),
            NotificationKinds.Comment when what.Count > 1 => Fill(w.Comments, item, what.Count, Apart(Value(what.Data, "who"))),
            NotificationKinds.Comment => Fill(w.Comment, Apart(Value(what.Data, "who")), item),
            NotificationKinds.Report => Fill(what.Data["failed"]?.ToString() switch { null => w.Report, "partly" => w.ReportPartly, _ => w.ReportFailed }, item),
            _ => item,
        };
    }

    /// <summary>A mail with a link that does one thing for an account.</summary>
    public static Mail Account(string? language, string purpose, string organisation, MailMember member, string link)
    {
        Words w = In(language);
        (string subject, string body, string button) = purpose switch
        {
            "invite" => (Fill(w.InviteSubject, organisation), w.InviteBody, w.InviteButton),
            "verify" => (w.VerifySubject, w.VerifyBody, w.VerifyButton),
            _ => (w.ResetSubject, w.ResetBody, w.ResetButton),
        };
        return Compose(language, member.Email!, member.FullName, subject, [Fill(w.Hello, Apart(member.FullName ?? member.Name)), Fill(body, Apart(member.Name), Apart(organisation))],
            [], (button, link), $"{w.Link}\n{link}", null);
    }

    /// <summary>A mail that says mail works.</summary>
    public static Mail Test(string? language, string organisation, string to, string address) =>
        Compose(language, to, null, Fill(In(language).TestSubject, organisation), [In(language).TestBody], [], (Fill(In(language).Open, organisation), address + "/studio/"), null, null);

    /// <summary>What is new for a member, in one mail.</summary>
    public static Mail Digest(string? language, string organisation, MailDue due, string address)
    {
        Words w = In(language);
        (string, string)[] lines = [.. due.What.Take(20).Select(n => (Sentence(language, n), address + n.Link))];
        string subject = due.What.Count == 1 ? lines[0].Item1 : Fill(w.ManySubject, organisation, due.What.Count);
        return Compose(language, due.Email, due.Name, subject, [Fill(w.Hello, Apart(due.Name)), Fill(w.ManyBody, Apart(organisation))], lines,
            (w.All, address + "/studio/notifications.html"), null, w.Footer, due.What.Count > lines.Length ? Fill(w.More, due.What.Count - lines.Length) : null);
    }

    /// <summary>A report that was made, to one who gets it — ADR-404 §5.5.</summary>
    /// <param name="language">The organisation's language.</param>
    /// <param name="to">The address.</param>
    /// <param name="name">Whose it is, or null for somebody who is no member.</param>
    /// <param name="subject">The report's name and its day.</param>
    /// <param name="words">What whoever sends it wrote to go with it, or null.</param>
    /// <param name="from">Who sends it.</param>
    /// <param name="pages">How many pages it has.</param>
    /// <param name="megabytes">Its size, where it is too large to go along, or null.</param>
    /// <param name="link">Where it is opened, for who may.</param>
    /// <param name="replies">Whether an answer reaches whoever sends it.</param>
    public static Mail Report(string? language, string to, string? name, string subject, string? words, string from, int pages, string? megabytes, string? link, bool replies)
    {
        Words w = In(language);
        string[] own = words?.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        string what = megabytes is not null ? Fill(w.TooLarge, megabytes) : pages == 1 ? w.AttachedOne : Fill(w.Attached, pages);
        return Compose(language, to, name, subject, [.. name is null ? [] : new[] { Fill(w.Hello, Apart(name)) }, .. own, what], [],
            link is null ? null : (w.OpenReport, link), null, Fill(name is not null ? w.ReportFooter : replies ? w.ReportAnswer : w.ReportAsk, Apart(from)));
    }

    private static Mail Compose(
        string? language, string to, string? name, string subject, string[] paragraphs, (string Text, string Link)[] lines, (string Text, string Link)? button, string? after, string? footer, string? more = null)
    {
        StringBuilder text = new();
        HtmlBuilder page = new();
        string code = Languages.ContainsKey(language ?? string.Empty) ? language! : "en", side = code == "ar" ? "rtl" : "ltr";

        page.Append($"<!doctype html><html lang=\"{code}\" dir=\"{side}\"><body style=\"margin:0;padding:24px;background:#f4f6f8;color:#1d2733;font:16px/1.5 'IBM Plex Sans',Segoe UI,Arial,sans-serif\">");
        page.Append($"<div dir=\"{side}\" style=\"max-width:560px;margin:0 auto;padding:24px;background:#ffffff;border:1px solid #d5dbe2\">");

        foreach (string paragraph in paragraphs)
        {
            text.Append(paragraph).Append("\n\n");
            page.Append($"<p style=\"margin:0 0 16px\">{paragraph}</p>");
        }

        if (lines.Length > 0)
        {
            page.Append($"<ul style=\"margin:0 0 16px;padding-inline-start:20px\">");

            foreach ((string line, string link) in lines)
            {
                text.Append("- ").Append(line).Append("\n  ").Append(link).Append('\n');
                page.Append($"<li style=\"margin:0 0 8px\"><a style=\"color:#0b5cab\" href=\"{link}\">{line}</a></li>");
            }

            if (more is not null)
            {
                text.Append("- ").Append(more).Append('\n');
                page.Append($"<li style=\"margin:0 0 8px\">{more}</li>");
            }

            text.Append('\n');
            page.Append($"</ul>");
        }

        if (button is { } press)
        {
            text.Append(press.Text).Append(":\n").Append(press.Link).Append('\n');
            page.Append($"<p style=\"margin:0 0 16px\"><a style=\"display:inline-block;padding:10px 18px;background:#0b5cab;color:#ffffff;text-decoration:none\" href=\"{press.Link}\">{press.Text}</a></p>");
        }

        foreach (string small in new[] { after, footer }.OfType<string>())
        {
            Html said = Html.Join(Html.Markup("<br>"), small.Split('\n').Select(Html.Text));
            page.Append($"<p style=\"margin:0 0 8px;color:#4a5665;font-size:14px;word-break:break-word\">{said}</p>");
        }

        if (footer is not null)
        {
            text.Append('\n').Append(footer).Append('\n');
        }

        page.Append($"</div></body></html>");
        return new Mail(to, name, subject, text.ToString(), page.ToString());
    }
}
