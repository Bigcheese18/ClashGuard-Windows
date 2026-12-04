using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace ClashGuard
{
    /// <summary>
    /// The UI language, Chinese or English. 设置 → 语言 chooses 跟随系统 (the default: Chinese when
    /// Windows is set to Chinese, English otherwise), 中文 or English; the choice takes effect when
    /// ClashGuard starts again. Each text stays where it is used: L.T("中文", "English").
    /// Logs, the scripts and the profile written to Clash Verge are not translated.
    /// </summary>
    static class L
    {
        public const string Auto = "auto", Chinese = "zh", EnglishCode = "en";

        static readonly bool _english = Decide();

        /// <summary>The UI is in English (decided once, when ClashGuard starts).</summary>
        public static bool English { get { return _english; } }

        /// <summary>The text for the UI language.</summary>
        public static string T(string zh, string en) { return _english ? en : zh; }

        /// <summary>A count with its noun: N("3 次断网"-style zh, n, "cut", "cuts") → "3 次断网" / "3 cuts".
        /// The zh text is written whole by the caller (with n in it); the English picks one or many.</summary>
        public static string N(string zh, long n, string one, string many) { return _english ? n + " " + (n == 1 ? one : many) : zh; }

        static string FilePath { get { return Path.Combine(Paths.DataDir, "language.txt"); } }

        /// <summary>What 设置 → 语言 says: <see cref="Auto"/>, <see cref="Chinese"/> or <see cref="EnglishCode"/>.</summary>
        public static string Choice
        {
            get
            {
                try
                {
                    if (!File.Exists(FilePath)) return Auto;
                    string c = File.ReadAllText(FilePath, Encoding.UTF8).Trim().ToLowerInvariant();
                    return c == Chinese || c == EnglishCode ? c : Auto;
                }
                catch { return Auto; }
            }
        }

        /// <summary>Saves the choice; it applies from the next start.</summary>
        public static void SetChoice(string choice)
        {
            if (choice == Chinese || choice == EnglishCode) File.WriteAllText(FilePath, choice, new UTF8Encoding(false));
            else if (File.Exists(FilePath)) File.Delete(FilePath);
        }

        /// <summary>Windows shows Chinese (any variant).</summary>
        public static bool SystemChinese
        {
            get { return string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>The language the choice gives on this machine.</summary>
        public static bool EnglishFor(string choice)
        {
            if (choice == EnglishCode) return true;
            if (choice == Chinese) return false;
            return !SystemChinese;
        }

        static bool Decide()
        {
            // CLASHGUARD_LANG=en|zh: for previews and tests, without touching the saved choice.
            string env = Environment.GetEnvironmentVariable("CLASHGUARD_LANG");
            if (!string.IsNullOrEmpty(env)) return EnglishFor(env.Trim().ToLowerInvariant());
            return EnglishFor(Choice);
        }
    }
}
