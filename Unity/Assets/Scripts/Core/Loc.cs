using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// On-screen text in English by default, Korean or Japanese when the system language is one of them. The
    /// settings menu can pick a language instead (Choice). Text without a Japanese version shows in English.
    /// </summary>
    public static class Loc
    {
        public enum Language { System, English, Korean, Japanese }

        public static Language Choice = Language.System;

        static readonly SystemLanguage SystemLang = Application.systemLanguage;

        /// <summary>The language the text is shown in now.</summary>
        public static Language Current =>
            Choice != Language.System ? Choice
            : SystemLang == SystemLanguage.Korean ? Language.Korean
            : SystemLang == SystemLanguage.Japanese ? Language.Japanese
            : Language.English;

        public static bool Korean => Current == Language.Korean;

        public static string T(string english, string korean) => Current == Language.Korean ? korean : english;

        public static string T(string english, string korean, string japanese) =>
            Current == Language.Korean ? korean : Current == Language.Japanese ? japanese : english;
    }
}
