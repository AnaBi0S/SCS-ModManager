using System.Globalization;

namespace ScsModManager.Core;

/// <summary>Язык окна. Ключ перевода - сам русский текст, английский лежит в English.cs.</summary>
public static class L
{
    public static bool IsEnglish { get; set; }

    public static string T(string russian) => IsEnglish ? English.Words.GetValueOrDefault(russian, russian) : russian;

    /// <summary>Текст с подстановками: переводится шаблон с {0}, {1}.</summary>
    public static string F(FormattableString russian) => string.Format(CultureInfo.CurrentCulture, T(russian.Format), russian.GetArguments());
}
