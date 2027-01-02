using System;
using System.Collections.Generic;
using System.Globalization;

namespace Graticula.Host.Reports;

/// <summary>What a report says of its own, in the organisation's language, and how it writes a number and a date.</summary>
internal sealed record ReportWords(
    string Made, string Page, string NoValue, string Others, string First, string Nothing, string Unread, string Day, string Week, string Month, string Year, string Since, string Count,
    string Sum, string Average, string Least, string Most, string WeekOf, string Rule, string Found, string New, string Corrected, string NotChecked, string LastRun, string NeverRun, string Groups,
    string By, string NotOver, string Kinds)
{
    private static readonly Dictionary<string, ReportWords> Languages = new(StringComparer.Ordinal)
    {
        ["en"] = new("Made on {0}", "Page {0} of {1}", "Not filled in", "Others", "The first {0} of {1}.", "There is nothing to show.", "This part could not be read.",
            "In the last day.", "In the last 7 days.", "In the last 30 days.", "In the last year.", "Since {0}.", "Number of records", "Total of {0}", "Average of {0}", "Smallest {0}", "Largest {0}", "Week of {0}",
            "Rule", "Findings", "New", "Corrected", "Could not be checked", "Checked on {0}.", "This check was not run yet.", "Only the {0} largest groups are shown.",
            "{0}, by {1}", "{0} is not over yet.", "Numbers|Chart|Table|Map|Data quality"),
        ["tr"] = new("{0} tarihinde hazırlandı", "Sayfa {0} / {1}", "Doldurulmamış", "Diğerleri", "{1} kaydın ilk {0} tanesi.", "Gösterilecek bir şey yok.", "Bu bölüm okunamadı.",
            "Son bir gün.", "Son 7 gün.", "Son 30 gün.", "Son bir yıl.", "{0} tarihinden beri.", "Kayıt sayısı", "{0} toplamı", "{0} ortalaması", "En küçük {0}", "En büyük {0}", "{0} haftası",
            "Kural", "Bulgu", "Yeni", "Düzeltilen", "Denetlenemedi", "{0} tarihinde denetlendi.", "Bu denetim henüz çalıştırılmadı.", "Yalnızca en büyük {0} grup gösteriliyor.",
            "{0} ({1} alanına göre)", "{0} henüz bitmedi.", "Sayılar|Grafik|Tablo|Harita|Veri kalitesi"),
        ["de"] = new("Erstellt am {0}", "Seite {0} von {1}", "Nicht ausgefüllt", "Übrige", "Die ersten {0} von {1}.", "Es gibt nichts anzuzeigen.", "Dieser Teil konnte nicht gelesen werden.",
            "Am letzten Tag.", "In den letzten 7 Tagen.", "In den letzten 30 Tagen.", "Im letzten Jahr.", "Seit {0}.", "Anzahl der Datensätze", "Summe von {0}", "Durchschnitt von {0}", "Kleinster Wert von {0}", "Größter Wert von {0}", "Woche vom {0}",
            "Regel", "Befunde", "Neu", "Berichtigt", "Nicht prüfbar", "Geprüft am {0}.", "Diese Prüfung lief noch nicht.", "Nur die {0} größten Gruppen werden gezeigt.",
            "{0}, nach {1}", "{0} ist noch nicht vorbei.", "Zahlen|Diagramm|Tabelle|Karte|Datenqualität"),
        ["es"] = new("Elaborado el {0}", "Página {0} de {1}", "Sin rellenar", "Otros", "Los primeros {0} de {1}.", "No hay nada que mostrar.", "No se pudo leer esta parte.",
            "En el último día.", "En los últimos 7 días.", "En los últimos 30 días.", "En el último año.", "Desde el {0}.", "Número de registros", "Total de {0}", "Promedio de {0}", "{0}, mínimo", "{0}, máximo", "Semana del {0}",
            "Regla", "Hallazgos", "Nuevos", "Corregidos", "No se pudo comprobar", "Comprobado el {0}.", "Esta comprobación aún no se ha ejecutado.", "Solo se muestran los {0} grupos más grandes.",
            "{0}, por {1}", "{0} aún no ha terminado.", "Números|Gráfico|Tabla|Mapa|Calidad de los datos"),
        ["hi"] = new("{0} को बनाई गई", "पृष्ठ {0} / {1}", "भरा नहीं गया", "अन्य", "{1} में से पहले {0}।", "दिखाने के लिए कुछ नहीं है।", "यह भाग पढ़ा नहीं जा सका।",
            "पिछले एक दिन में।", "पिछले 7 दिनों में।", "पिछले 30 दिनों में।", "पिछले एक वर्ष में।", "{0} से।", "रिकॉर्ड की संख्या", "{0} का योग", "{0} का औसत", "सबसे छोटा {0}", "सबसे बड़ा {0}", "{0} का सप्ताह",
            "नियम", "निष्कर्ष", "नए", "सुधारे गए", "जाँचा नहीं जा सका", "{0} को जाँचा गया।", "यह जाँच अभी तक नहीं चली।", "केवल {0} सबसे बड़े समूह दिखाए गए हैं।",
            "{0}, {1} के अनुसार", "{0} अभी पूरा नहीं हुआ है।", "संख्याएँ|चार्ट|तालिका|मानचित्र|डेटा गुणवत्ता"),
        ["ar"] = new("أُعد في {0}", "صفحة {0} من {1}", "غير معبأ", "أخرى", "أول {0} من أصل {1}.", "لا يوجد ما يُعرض.", "تعذرت قراءة هذا الجزء.",
            "خلال اليوم الأخير.", "خلال آخر 7 أيام.", "خلال آخر 30 يومًا.", "خلال السنة الأخيرة.", "منذ {0}.", "عدد السجلات", "مجموع {0}", "متوسط {0}", "أصغر {0}", "أكبر {0}", "أسبوع {0}",
            "القاعدة", "النتائج", "جديدة", "مصححة", "تعذر فحصها", "فُحص في {0}.", "لم يُشغَّل هذا الفحص بعد.", "تظهر أكبر {0} مجموعات فقط.",
            "{0} حسب {1}", "لم ينتهِ {0} بعد.", "الأرقام|المخطط|الجدول|الخريطة|جودة البيانات"),
    };

    /// <summary>The words of a language, or English.</summary>
    public static ReportWords In(string language) => Languages.GetValueOrDefault(language) ?? Languages["en"];

    /// <summary>The language itself, or English where there are no words in it.</summary>
    public static string Known(string? language) => Languages.ContainsKey(language ?? string.Empty) ? language! : "en";

    /// <summary>How a language writes its numbers and dates, with the digits and the signs the report's faces and sums are made for.</summary>
    public static CultureInfo Culture(string language)
    {
        CultureInfo culture = (CultureInfo)CultureInfo.GetCultureInfo(language).Clone();

        if (language == "ar")
        {
            culture.NumberFormat = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
            culture.DateTimeFormat.Calendar = new GregorianCalendar();
        }

        return culture;
    }

    /// <summary>Fills a sentence.</summary>
    public static string Fill(string text, params object[] values) => string.Format(CultureInfo.InvariantCulture, text, values);
}
