namespace GuestFlow.Web;

/// <summary>Guest-page strings in the languages the hotel's guests mostly speak.</summary>
public static class GuestText
{
    public static readonly string[] Languages = ["tr", "en", "de", "ru"];

    private static readonly Dictionary<string, Dictionary<string, string>> Texts = new()
    {
        ["tr"] = new()
        {
            ["title"] = "Nasıl yardımcı olabiliriz?", ["room"] = "Oda", ["text"] = "Talebiniz",
            ["placeholder"] = "Örn: Klima çalışmıyor, iki havlu daha rica ediyorum…", ["name"] = "Adınız (isteğe bağlı)",
            ["photo"] = "Fotoğraf (isteğe bağlı)", ["send"] = "Gönder",
            ["sent"] = "Talebiniz alındı. İlgili ekibimiz en kısa sürede ilgilenecek.", ["another"] = "Yeni talep",
            ["privacy"] = "Talebiniz yalnızca bu hizmet için işlenir ve konaklamanızdan sonra anonimleştirilir.",
        },
        ["en"] = new()
        {
            ["title"] = "How can we help?", ["room"] = "Room", ["text"] = "Your request",
            ["placeholder"] = "e.g. The air conditioning isn't working, two more towels please…", ["name"] = "Your name (optional)",
            ["photo"] = "Photo (optional)", ["send"] = "Send",
            ["sent"] = "We received your request. The right team will take care of it shortly.", ["another"] = "New request",
            ["privacy"] = "Your request is processed only for this service and anonymized after your stay.",
        },
        ["de"] = new()
        {
            ["title"] = "Wie können wir helfen?", ["room"] = "Zimmer", ["text"] = "Ihr Anliegen",
            ["placeholder"] = "z. B. Die Klimaanlage funktioniert nicht, bitte zwei weitere Handtücher…", ["name"] = "Ihr Name (optional)",
            ["photo"] = "Foto (optional)", ["send"] = "Senden",
            ["sent"] = "Ihr Anliegen ist eingegangen. Das zuständige Team kümmert sich in Kürze darum.", ["another"] = "Neues Anliegen",
            ["privacy"] = "Ihr Anliegen wird nur für diesen Service verarbeitet und nach Ihrem Aufenthalt anonymisiert.",
        },
        ["ru"] = new()
        {
            ["title"] = "Чем мы можем помочь?", ["room"] = "Номер", ["text"] = "Ваш запрос",
            ["placeholder"] = "Например: не работает кондиционер, принесите ещё два полотенца…", ["name"] = "Ваше имя (необязательно)",
            ["photo"] = "Фото (необязательно)", ["send"] = "Отправить",
            ["sent"] = "Ваш запрос получен. Ответственная служба скоро им займётся.", ["another"] = "Новый запрос",
            ["privacy"] = "Ваш запрос обрабатывается только для этой услуги и обезличивается после вашего отъезда.",
        },
    };

    public static string Get(string lang, string key) =>
        Texts.TryGetValue(lang, out var t) && t.TryGetValue(key, out var s) ? s : Texts["en"][key];

    /// <summary>Explicit choice wins; otherwise the browser's first supported language; otherwise English.</summary>
    public static string Pick(string? requested, string? acceptLanguage)
    {
        if (requested is not null && Languages.Contains(requested))
            return requested;
        foreach (var part in (acceptLanguage ?? string.Empty).Split(','))
        {
            var code = part.Trim().Split(';')[0].Split('-')[0].ToLowerInvariant();
            if (Languages.Contains(code))
                return code;
        }
        return "en";
    }
}
