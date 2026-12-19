namespace Sesway.Mac;

// Strings that only the macOS shell shows (menus, startup errors, RDP client hint). They live
// here, not in web/en.json and web/uk.json, so the shared interface files stay the same on
// every system. Everything else comes from the shared translations.
internal static class Texts
{
    private static readonly Dictionary<string,(string Uk, string En)> all = new()
    {
        ["about"] = ("Про Sesway","About Sesway"),
        ["hide"] = ("Сховати Sesway","Hide Sesway"),
        ["hideOthers"] = ("Сховати інші","Hide Others"),
        ["showAll"] = ("Показати всі","Show All"),
        ["quit"] = ("Завершити Sesway","Quit Sesway"),
        ["edit"] = ("Правка","Edit"),
        ["undo"] = ("Відмінити","Undo"),
        ["redo"] = ("Повторити","Redo"),
        ["cut"] = ("Вирізати","Cut"),
        ["copy"] = ("Копіювати","Copy"),
        ["paste"] = ("Вставити","Paste"),
        ["selectAll"] = ("Вибрати все","Select All"),
        ["view"] = ("Вигляд","View"),
        ["fullScreen"] = ("Повний екран","Enter Full Screen"),
        ["window"] = ("Вікно","Window"),
        ["minimize"] = ("Згорнути","Minimize"),
        ["zoom"] = ("Масштабувати","Zoom"),
        ["help"] = ("Довідка","Help"),
        ["website"] = ("Сайт Sesway","Sesway Website"),
        ["keychainMissing"] = ("Не вдалося відкрити ключ даних Sesway у Keychain. Якщо macOS питала дозвіл, натисніть «Дозволити завжди» і відкрийте Sesway знову.",
            "Sesway could not read its data key from the Keychain. If macOS asked for access, choose Always Allow and open Sesway again."),
        ["startupMac"] = ("Не вдалося запустити Sesway. Можливо, файли програми пошкоджено: завантажте її заново з sesway.com.",
            "Cannot start Sesway. The app files may be damaged: download it again from sesway.com."),
        ["noRdpClientTitle"] = ("Потрібен клієнт RDP","An RDP client is needed"),
        ["noRdpClient"] = ("На Mac підключення RDP відкриваються у безплатній програмі Windows App від Microsoft (або у FreeRDP з Homebrew). Встановіть Windows App з App Store і спробуйте ще раз.",
            "On a Mac, RDP connections open in Microsoft's free Windows App (or FreeRDP from Homebrew). Install Windows App from the App Store and try again."),
        ["openAppStore"] = ("Відкрити App Store","Open App Store"),
    };

    public static string Get(string key, string language) =>
        all.TryGetValue(key,out var text) ? language == "en" ? text.En : text.Uk : key;
}
