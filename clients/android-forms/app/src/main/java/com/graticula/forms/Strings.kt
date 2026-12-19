package com.graticula.forms

import java.util.Locale

/**
 * The app's own words in the device's language, keyed by their English text as the web form's `t('…')` is, so the two
 * clients can share a catalogue later. English is the key and the fallback; Turkish is the first translation
 * (ADR-363 §5.9). `{0}`, `{1}` are filled in order.
 */
object Strings {
    private val tr = mapOf(
        "Administrator" to "Yönetici",
        "Back" to "Geri",
        "Camera" to "Kamera",
        "Cancel" to "Vazgeç",
        "Change organization" to "Kurumu değiştir",
        "Change organization?" to "Kurum değiştirilsin mi?",
        "Change" to "Değiştir",
        "Choose a date" to "Tarih seçin",
        "Choose a time" to "Saat seçin",
        "Clear signature" to "İmzayı temizle",
        "Clear" to "Temizle",
        "Close" to "Kapat",
        "Collect" to "Topla",
        "Continue without signing in" to "Oturum açmadan devam et",
        "Done" to "Bitti",
        "Enter a number." to "Bir sayı girin.",
        "Enter a whole number." to "Bir tam sayı girin.",
        "Enter your organization's address." to "Kurumunuzun adresini girin.",
        "Fill in another" to "Bir tane daha doldur",
        "Fill in your organization's forms, online or with no signal." to "Kurumunuzun formlarını doldurun; bağlantı olsa da olmasa da.",
        "Gallery" to "Galeri",
        "It is sent when you are back online." to "Bağlantı geldiğinde gönderilir.",
        "Keep filling in" to "Doldurmaya devam et",
        "Leave this form?" to "Formdan çıkılsın mı?",
        "Leave" to "Çık",
        "Location is off on this device." to "Bu cihazda konum kapalı.",
        "Location permission was not given." to "Konum izni verilmedi.",
        "My forms" to "Formlarım",
        "No connection, and this form has not been opened on this device before." to "Bağlantı yok ve bu form bu cihazda daha önce açılmadı.",
        "No connection. Forms you opened before still open." to "Bağlantı yok. Daha önce açtığınız formlar yine açılır.",
        "No forms are shared with you yet." to "Sizinle henüz paylaşılmış form yok.",
        "Not answered" to "Yanıtlanmadı",
        "Not sent" to "Gönderilmedi",
        "Not signed in" to "Oturum açılmadı",
        "Open the web form" to "Web formunu aç",
        "Outbox" to "Giden kutusu",
        "Public forms only" to "Yalnız herkese açık formlar",
        "Publisher" to "Yayıncı",
        "Refresh" to "Yenile",
        "Refused." to "Reddedildi.",
        "Remove" to "Kaldır",
        "Saved in the Outbox" to "Giden kutusuna kaydedildi",
        "Send" to "Gönder",
        "Sent" to "Gönderildi",
        "Sign above with your finger." to "Yukarıya parmağınızla imzalayın.",
        "Sign in" to "Oturum aç",
        "Sign out" to "Oturumu kapat",
        "Sign out?" to "Oturum kapatılsın mı?",
        "Signature" to "İmza",
        "Submit" to "Gönder",
        "The device did not find its position. Try again in the open." to "Cihaz konumunu bulamadı. Açık alanda yeniden deneyin.",
        "The server could not be reached." to "Sunucuya ulaşılamadı.",
        "This answer is not allowed." to "Bu yanıt kabul edilmiyor.",
        "This app cannot fill in this form yet" to "Bu uygulama bu formu henüz dolduramıyor",
        "This question needs an answer." to "Bu soru yanıt bekliyor.",
        "Update my position" to "Konumumu güncelle",
        "Use my position" to "Konumumu kullan",
        "User" to "Kullanıcı",
        "Viewer" to "Görüntüleyici",
        "Without signing in you see only forms shared with everyone." to "Oturum açmadan yalnız herkesle paylaşılan formları görürsünüz.",
        "You can sign in again at any time." to "İstediğiniz zaman yeniden oturum açabilirsiniz.",
        "Your answers are not saved." to "Yanıtlarınız kaydedilmez.",
        "Your organization's address" to "Kurumunuzun adresi",
        "Your sign-in has ended. Sign in again." to "Oturumunuz sona erdi. Yeniden oturum açın.",
        "It uses:" to "Kullandıkları:",
        "Signed in as {0}" to "{0} olarak oturum açıldı",
        "Signed in" to "Oturum açıldı",
        "{0} submission(s) in the Outbox are kept on this device and sent when you are back." to "Giden kutusundaki {0} gönderim bu cihazda kalır, döndüğünüzde gönderilir.",
        "Thank you. Your answers reached {0}." to "Teşekkürler. Yanıtlarınız {0} kurumuna ulaştı.",
        "the organization" to "kurum",
        "1 question needs your attention." to "1 soru ilginizi bekliyor.",
        "{0} questions need your attention." to "{0} soru ilginizi bekliyor.",
        "{0} of {1}" to "{0} / {1}",
        "Add {0}" to "{0} ekle",
        "Remove item {0}" to "{0}. öğeyi kaldır",
        "Accuracy ±{0} m" to "Doğruluk ±{0} m",
        "Could not reach {0}. Check the address and your connection." to "{0} adresine ulaşılamadı. Adresi ve bağlantınızı denetleyin.",
        "{0} does not answer as a Graticula organization. ({1})" to "{0} bir Graticula kurumu gibi yanıt vermiyor. ({1})",
        "{0}\n\nIt is kept in the Outbox." to "{0}\n\nGiden kutusunda tutuluyor.",
        "Questions of type {0} ({1})" to "{0} türünde sorular ({1})",
        "The function {0}()" to "{0}() işlevi",
        "Drawing on a picture ({0})" to "Resim üzerine çizim ({0})",
        "A repeat with a set number of items ({0})" to "Öğe sayısı belirli tekrar ({0})",
        "Public · " to "Herkese açık · ",
        "No layer for {0}." to "{0} için katman yok.",
    )

    fun t(english: String, vararg args: Any?): String {
        val lang = Locale.getDefault().language
        var s = (if (lang == "tr") tr[english] else null) ?: english
        args.forEachIndexed { i, a -> s = s.replace("{$i}", a.toString()) }
        return s
    }
}

fun t(english: String, vararg args: Any?) = Strings.t(english, *args)
