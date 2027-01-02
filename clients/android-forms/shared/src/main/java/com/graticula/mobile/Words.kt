package com.graticula.mobile

import java.util.Locale

/**
 * The words the apps share, in the device's language and keyed by their English text, and the place an app adds its own (ADR-363 §5.9).
 * English is the key and the fallback; `{0}`, `{1}` are filled in order.
 */
object Words {
    /** The app's own words, by language. */
    @Volatile var app: Map<String, Map<String, String>> = emptyMap()

    val shared: Map<String, Map<String, String>> = mapOf(
        "tr" to mapOf(
            "{0} tasks wait for you in {1}" to "{1}: {0} görev sizi bekliyor",
            "{0} waits for you in {1}" to "{0} adımı sizi bekliyor: {1}",
            "{0} failed in {1}" to "{0} adımı yapılamadı: {1}",
            "{0}: {1} alerts, the latest for {2}" to "{0}: {1} uyarı, sonuncusu {2}",
            "{0}: alert for {1}" to "{0}: {1} için uyarı",
            "{0} new records" to "{0} yeni kayıt",
            "A new record" to "Yeni bir kayıt",
            "{0} new comments, the latest from {1}" to "{0} yeni yorum, sonuncusu {1}",
            "{0} commented" to "{0} yorum yazdı",
            "Something new" to "Yeni bir şey var",
            "What is new for you" to "Sizin için yenilikler",
            "No browser on this phone opens it." to "Bu telefonda bunu açan bir tarayıcı yok.",
            "Notifications" to "Bildirimler",
            "Notifications, {0} unread" to "Bildirimler, okunmamış {0}",
            "Administrator" to "Yönetici",
            "Continue without signing in" to "Oturum açmadan devam et",
            "Enter your organization's address." to "Kurumunuzun adresini girin.",
            "Not signed in" to "Oturum açılmadı",
            "Public forms only" to "Yalnız herkese açık formlar",
            "Publisher" to "Yayıncı",
            "Sign in" to "Oturum aç",
            "The server could not be reached." to "Sunucuya ulaşılamadı.",
            "User" to "Kullanıcı",
            "Viewer" to "Görüntüleyici",
            "Your organization's address" to "Kurumunuzun adresi",
            "Your sign-in has ended. Sign in again." to "Oturumunuz sona erdi. Yeniden oturum açın.",
            "Signed in as {0}" to "{0} olarak oturum açıldı",
            "Signed in" to "Oturum açıldı",
            "For example {0}" to "Örneğin {0}",
            "Could not reach {0}. Check the address and your connection." to "{0} adresine ulaşılamadı. Adresi ve bağlantınızı denetleyin.",
            "{0} does not answer as a Graticula organization. ({1})" to "{0} bir Graticula kurumu gibi yanıt vermiyor. ({1})",
            "The server answered {0}." to "Sunucu {0} yanıtını verdi.",
            "The sign-in answer was not for this request." to "Oturum açma yanıtı bu isteğe ait değildi.",
            "The sign-in page sent no code back." to "Oturum açma sayfası kod göndermedi.",
        ),
        "de" to mapOf(
            "{0} tasks wait for you in {1}" to "{0} Aufgaben warten auf Sie in {1}",
            "{0} waits for you in {1}" to "{0} wartet auf Sie in {1}",
            "{0} failed in {1}" to "{0} ist fehlgeschlagen in {1}",
            "{0}: {1} alerts, the latest for {2}" to "{0}: {1} Warnungen, die letzte für {2}",
            "{0}: alert for {1}" to "{0}: Warnung für {1}",
            "{0} new records" to "{0} neue Datensätze",
            "A new record" to "Ein neuer Datensatz",
            "{0} new comments, the latest from {1}" to "{0} neue Kommentare, der letzte von {1}",
            "{0} commented" to "{0} hat kommentiert",
            "Something new" to "Etwas Neues",
            "What is new for you" to "Neues für Sie",
            "No browser on this phone opens it." to "Auf diesem Telefon ist kein Browser, der das öffnet.",
            "Notifications" to "Benachrichtigungen",
            "Notifications, {0} unread" to "Benachrichtigungen, {0} ungelesen",
            "Administrator" to "Administrator",
            "Continue without signing in" to "Ohne Anmeldung fortfahren",
            "Enter your organization's address." to "Geben Sie die Adresse Ihrer Organisation ein.",
            "Not signed in" to "Nicht angemeldet",
            "Public forms only" to "Nur öffentliche Formulare",
            "Publisher" to "Publisher",
            "Sign in" to "Anmelden",
            "The server could not be reached." to "Der Server war nicht erreichbar.",
            "User" to "Benutzer",
            "Viewer" to "Viewer",
            "Your organization's address" to "Adresse Ihrer Organisation",
            "Your sign-in has ended. Sign in again." to "Ihre Anmeldung ist abgelaufen. Melden Sie sich erneut an.",
            "Signed in as {0}" to "Angemeldet als {0}",
            "Signed in" to "Angemeldet",
            "For example {0}" to "Zum Beispiel {0}",
            "Could not reach {0}. Check the address and your connection." to "{0} ist nicht erreichbar. Prüfen Sie die Adresse und Ihre Verbindung.",
            "{0} does not answer as a Graticula organization. ({1})" to "{0} antwortet nicht als Graticula-Organisation. ({1})",
            "The server answered {0}." to "Der Server antwortete {0}.",
            "The sign-in answer was not for this request." to "Die Anmeldeantwort gehörte nicht zu dieser Anfrage.",
            "The sign-in page sent no code back." to "Die Anmeldeseite hat keinen Code zurückgesendet.",
        ),
        "es" to mapOf(
            "{0} tasks wait for you in {1}" to "{0} tareas le esperan en {1}",
            "{0} waits for you in {1}" to "{0} le espera en {1}",
            "{0} failed in {1}" to "{0} falló en {1}",
            "{0}: {1} alerts, the latest for {2}" to "{0}: {1} alertas, la última de {2}",
            "{0}: alert for {1}" to "{0}: alerta de {1}",
            "{0} new records" to "{0} registros nuevos",
            "A new record" to "Un registro nuevo",
            "{0} new comments, the latest from {1}" to "{0} comentarios nuevos, el último de {1}",
            "{0} commented" to "{0} comentó",
            "Something new" to "Hay algo nuevo",
            "What is new for you" to "Novedades para usted",
            "No browser on this phone opens it." to "En este teléfono no hay un navegador que lo abra.",
            "Notifications" to "Notificaciones",
            "Notifications, {0} unread" to "Notificaciones, {0} sin leer",
            "Administrator" to "Administrador",
            "Continue without signing in" to "Continuar sin iniciar sesión",
            "Enter your organization's address." to "Escriba la dirección de su organización.",
            "Not signed in" to "Sin iniciar sesión",
            "Public forms only" to "Solo formularios públicos",
            "Publisher" to "Publicador",
            "Sign in" to "Iniciar sesión",
            "The server could not be reached." to "No se pudo conectar con el servidor.",
            "User" to "Usuario",
            "Viewer" to "Visualizador",
            "Your organization's address" to "Dirección de su organización",
            "Your sign-in has ended. Sign in again." to "Su sesión ha terminado. Inicie sesión de nuevo.",
            "Signed in as {0}" to "Sesión iniciada como {0}",
            "Signed in" to "Sesión iniciada",
            "For example {0}" to "Por ejemplo {0}",
            "Could not reach {0}. Check the address and your connection." to "No se pudo acceder a {0}. Compruebe la dirección y su conexión.",
            "{0} does not answer as a Graticula organization. ({1})" to "{0} no responde como una organización de Graticula. ({1})",
            "The server answered {0}." to "El servidor respondió {0}.",
            "The sign-in answer was not for this request." to "La respuesta de inicio de sesión no era para esta solicitud.",
            "The sign-in page sent no code back." to "La página de inicio de sesión no devolvió ningún código.",
        ),
        "ar" to mapOf(
            "{0} tasks wait for you in {1}" to "مهام في انتظارك في {1}: {0}",
            "{0} waits for you in {1}" to "{0} في انتظارك في {1}",
            "{0} failed in {1}" to "فشلت خطوة {0} في {1}",
            "{0}: {1} alerts, the latest for {2}" to "{0}: {1} من التنبيهات، آخرها لـ {2}",
            "{0}: alert for {1}" to "{0}: تنبيه لـ {1}",
            "{0} new records" to "السجلات الجديدة: {0}",
            "A new record" to "سجل جديد",
            "{0} new comments, the latest from {1}" to "التعليقات الجديدة: {0}، آخرها من {1}",
            "{0} commented" to "علّق {0}",
            "Something new" to "هناك شيء جديد",
            "What is new for you" to "الجديد لك",
            "No browser on this phone opens it." to "لا يوجد على هذا الهاتف متصفح يفتح هذا.",
            "Notifications" to "الإشعارات",
            "Notifications, {0} unread" to "الإشعارات، غير المقروء منها {0}",
            "Administrator" to "المسؤول",
            "Continue without signing in" to "المتابعة دون تسجيل الدخول",
            "Enter your organization's address." to "أدخل عنوان مؤسستك.",
            "Not signed in" to "لم يتم تسجيل الدخول",
            "Public forms only" to "النماذج العامة فقط",
            "Publisher" to "الناشر",
            "Sign in" to "تسجيل الدخول",
            "The server could not be reached." to "تعذر الوصول إلى الخادم.",
            "User" to "المستخدم",
            "Viewer" to "المشاهد",
            "Your organization's address" to "عنوان مؤسستك",
            "Your sign-in has ended. Sign in again." to "انتهت جلسة تسجيل الدخول. سجّل الدخول مرة أخرى.",
            "Signed in as {0}" to "تم تسجيل الدخول باسم {0}",
            "Signed in" to "تم تسجيل الدخول",
            "For example {0}" to "مثال: {0}",
            "Could not reach {0}. Check the address and your connection." to "تعذّر الوصول إلى {0}. تحقق من العنوان ومن اتصالك.",
            "{0} does not answer as a Graticula organization. ({1})" to "لا يستجيب {0} كمؤسسة Graticula. ({1})",
            "The server answered {0}." to "أجاب الخادم بـ {0}.",
            "The sign-in answer was not for this request." to "لم تكن إجابة تسجيل الدخول لهذا الطلب.",
            "The sign-in page sent no code back." to "لم تُرجع صفحة تسجيل الدخول أي رمز.",
        ),
        "hi" to mapOf(
            "{0} tasks wait for you in {1}" to "{1} में {0} कार्य आपकी प्रतीक्षा कर रहे हैं",
            "{0} waits for you in {1}" to "{0} {1} में आपकी प्रतीक्षा कर रहा है",
            "{0} failed in {1}" to "{0} {1} में विफल रहा",
            "{0}: {1} alerts, the latest for {2}" to "{0}: {1} चेतावनियाँ, सबसे नई {2} के लिए",
            "{0}: alert for {1}" to "{0}: {1} के लिए चेतावनी",
            "{0} new records" to "{0} नए रिकॉर्ड",
            "A new record" to "एक नया रिकॉर्ड",
            "{0} new comments, the latest from {1}" to "{0} नई टिप्पणियाँ, सबसे नई {1} की",
            "{0} commented" to "{0} ने टिप्पणी की",
            "Something new" to "कुछ नया है",
            "What is new for you" to "आपके लिए नया",
            "No browser on this phone opens it." to "इस फ़ोन पर इसे खोलने वाला कोई ब्राउज़र नहीं है।",
            "Notifications" to "सूचनाएँ",
            "Notifications, {0} unread" to "सूचनाएँ, {0} अपठित",
            "Administrator" to "व्यवस्थापक",
            "Continue without signing in" to "साइन इन किए बिना जारी रखें",
            "Enter your organization's address." to "अपने संगठन का पता दर्ज करें।",
            "Not signed in" to "साइन इन नहीं है",
            "Public forms only" to "केवल सार्वजनिक फ़ॉर्म",
            "Publisher" to "प्रकाशक",
            "Sign in" to "साइन इन करें",
            "The server could not be reached." to "सर्वर तक नहीं पहुँचा जा सका।",
            "User" to "उपयोगकर्ता",
            "Viewer" to "दर्शक",
            "Your organization's address" to "आपके संगठन का पता",
            "Your sign-in has ended. Sign in again." to "आपका साइन-इन समाप्त हो गया है। फिर से साइन इन करें।",
            "Signed in as {0}" to "{0} के रूप में साइन इन",
            "Signed in" to "साइन इन है",
            "For example {0}" to "उदाहरण के लिए {0}",
            "Could not reach {0}. Check the address and your connection." to "{0} तक नहीं पहुंच सके। पता और अपना कनेक्शन जांचें।",
            "{0} does not answer as a Graticula organization. ({1})" to "{0} Graticula संगठन के रूप में उत्तर नहीं देता। ({1})",
            "The server answered {0}." to "सर्वर ने {0} उत्तर दिया।",
            "The sign-in answer was not for this request." to "साइन-इन का उत्तर इस अनुरोध के लिए नहीं था।",
            "The sign-in page sent no code back." to "साइन-इन पेज ने कोई कोड वापस नहीं भेजा।",
        ),
    )

    fun t(english: String, vararg args: Any?): String {
        val lang = Locale.getDefault().language
        var s = app[lang]?.get(english) ?: shared[lang]?.get(english) ?: english
        args.forEachIndexed { i, a -> s = s.replace("{$i}", a.toString()) }
        return s
    }

    /** What is wrong with a set of words: a language without one, or a translation that lost a `{0}`. */
    fun wrong(all: Map<String, Map<String, String>>): List<String> {
        val slot = Regex("""\{\d+\}""")
        val keys = all.values.flatMap { it.keys }.toSet()
        return all.flatMap { (lang, words) ->
            keys.mapNotNull { k ->
                val v = words[k]
                if (v == null) "$lang lacks \"$k\""
                else if (slot.findAll(k).map { it.value }.toSet() != slot.findAll(v).map { it.value }.toSet()) "$lang \"$k\" -> \"$v\""
                else null
            }
        }
    }
}

internal fun t(english: String, vararg args: Any?) = Words.t(english, *args)
