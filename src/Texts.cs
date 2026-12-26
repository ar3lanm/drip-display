using System.Collections.Generic;

namespace DripDisplay
{
    /// <summary>
    /// Every word the user sees, in every language. To add a language, add one more block with
    /// the same keys; the language menu picks it up by itself. A missing key falls back to English.
    /// </summary>
    sealed class Texts
    {
        /// <summary>Culture code, name in its own language, and the short label on the language button.</summary>
        public readonly string Code, Name, Short;
        public readonly bool RightToLeft;
        readonly Dictionary<string, string> words;

        Texts(string code, string name, string shortName, bool rightToLeft, Dictionary<string, string> words)
        {
            Code = code; Name = name; Short = shortName; RightToLeft = rightToLeft; this.words = words;
        }

        public string this[string key]
        {
            get
            {
                string t;
                return words.TryGetValue(key, out t) ? t : All[0].words[key];
            }
        }
        public IEnumerable<string> Keys { get { return All[0].words.Keys; } }

        /// <summary>The language with this code, or English.</summary>
        public static Texts Find(string code)
        {
            foreach (var t in All) if (t.Code == code) return t;
            return All[0];
        }

        public static readonly Texts[] All =
        {
            new Texts("en", "English", "EN", false, new Dictionary<string, string> {
                { "names", "Hide icon names" }, { "namesOn", "On, glass icons" }, { "namesOff", "Off" },
                { "bar", "Glass taskbar" }, { "barOn", "On" }, { "barOff", "Off" },
                { "split", "Capsules" }, { "full", "One bar" },
                { "blur", "Blur" }, { "shine", "Glass effect" }, { "opacity", "Opacity" },
                { "autostart", "Start with Windows" }, { "quitAll", "Quit and go back to normal" },
                { "settings", "Settings" }, { "quit", "Quit" }, { "language", "Language" },
                { "close", "Close window" }, { "closeTip", "Close window (the app stays next to the clock)" } }),

            new Texts("zh-CN", "中文", "中", false, new Dictionary<string, string> {
                { "names", "隐藏图标名称" }, { "namesOn", "已开启，玻璃图标" }, { "namesOff", "已关闭" },
                { "bar", "玻璃任务栏" }, { "barOn", "已开启" }, { "barOff", "已关闭" },
                { "split", "分离胶囊" }, { "full", "完整长条" },
                { "blur", "模糊" }, { "shine", "玻璃效果" }, { "opacity", "不透明度" },
                { "autostart", "开机时启动" }, { "quitAll", "退出并恢复原样" },
                { "settings", "设置" }, { "quit", "退出" }, { "language", "语言" },
                { "close", "关闭窗口" }, { "closeTip", "关闭窗口（程序仍在时钟旁运行）" } }),

            new Texts("hi", "हिन्दी", "हि", false, new Dictionary<string, string> {
                { "names", "नाम छिपाएँ" }, { "namesOn", "चालू, काँच के आइकन" }, { "namesOff", "बंद" },
                { "bar", "काँच का टास्कबार" }, { "barOn", "चालू" }, { "barOff", "बंद" },
                { "split", "अलग कैप्सूल" }, { "full", "एक पूरी पट्टी" },
                { "blur", "धुंधलापन" }, { "shine", "काँच का असर" }, { "opacity", "अपारदर्शिता" },
                { "autostart", "Windows के साथ शुरू करें" }, { "quitAll", "बंद करें और सब पहले जैसा करें" },
                { "settings", "सेटिंग्स" }, { "quit", "बंद करें" }, { "language", "भाषा" },
                { "close", "विंडो बंद करें" }, { "closeTip", "विंडो बंद करें (ऐप घड़ी के पास चलता रहेगा)" } }),

            new Texts("es", "Español", "ES", false, new Dictionary<string, string> {
                { "names", "Ocultar nombres" }, { "namesOn", "Activado, con cristal" }, { "namesOff", "Desactivado" },
                { "bar", "Barra de cristal" }, { "barOn", "Activada" }, { "barOff", "Desactivada" },
                { "split", "Cápsulas" }, { "full", "Una sola barra" },
                { "blur", "Desenfoque" }, { "shine", "Efecto cristal" }, { "opacity", "Opacidad" },
                { "autostart", "Iniciar con Windows" }, { "quitAll", "Salir y volver a lo normal" },
                { "settings", "Configuración" }, { "quit", "Salir" }, { "language", "Idioma" },
                { "close", "Cerrar ventana" }, { "closeTip", "Cerrar ventana (la app sigue junto al reloj)" } }),

            new Texts("ar", "العربية", "ع", true, new Dictionary<string, string> {
                { "names", "إخفاء أسماء الأيقونات" }, { "namesOn", "مفعّل، أيقونات زجاجية" }, { "namesOff", "غير مفعّل" },
                { "bar", "شريط مهام زجاجي" }, { "barOn", "مفعّل" }, { "barOff", "غير مفعّل" },
                { "split", "كبسولات منفصلة" }, { "full", "شريط واحد كامل" },
                { "blur", "التمويه" }, { "shine", "تأثير الزجاج" }, { "opacity", "العتامة" },
                { "autostart", "التشغيل مع بدء Windows" }, { "quitAll", "الخروج والعودة إلى الوضع العادي" },
                { "settings", "الإعدادات" }, { "quit", "خروج" }, { "language", "اللغة" },
                { "close", "إغلاق النافذة" }, { "closeTip", "إغلاق النافذة (يبقى البرنامج بجانب الساعة)" } }),

            new Texts("fr", "Français", "FR", false, new Dictionary<string, string> {
                { "names", "Masquer les noms" }, { "namesOn", "Activé, icônes en verre" }, { "namesOff", "Désactivé" },
                { "bar", "Barre en verre" }, { "barOn", "Activée" }, { "barOff", "Désactivée" },
                { "split", "Capsules" }, { "full", "Une seule barre" },
                { "blur", "Flou" }, { "shine", "Effet verre" }, { "opacity", "Opacité" },
                { "autostart", "Lancer avec Windows" }, { "quitAll", "Quitter et revenir à la normale" },
                { "settings", "Paramètres" }, { "quit", "Quitter" }, { "language", "Langue" },
                { "close", "Fermer la fenêtre" }, { "closeTip", "Fermer la fenêtre (l’appli reste près de l’horloge)" } }),

            new Texts("fa", "فارسی", "فا", true, new Dictionary<string, string> {
                { "names", "مخفی کردن اسم‌ها" }, { "namesOn", "روشن، آیکون‌ها شیشه‌ای" }, { "namesOff", "خاموش" },
                { "bar", "تسک‌بار شیشه‌ای" }, { "barOn", "روشن" }, { "barOff", "خاموش" },
                { "split", "کپسول‌های جدا" }, { "full", "یک نوار کامل" },
                { "blur", "تاری" }, { "shine", "شیشه‌ای بودن" }, { "opacity", "کدری" },
                { "autostart", "اجرا با روشن شدن ویندوز" }, { "quitAll", "خروج و برگشت به حالت عادی" },
                { "settings", "تنظیمات" }, { "quit", "خروج" }, { "language", "زبان" },
                { "close", "بستن پنجره" }, { "closeTip", "بستن پنجره (برنامه کنار ساعت می‌ماند)" } }),
        };
    }
}
