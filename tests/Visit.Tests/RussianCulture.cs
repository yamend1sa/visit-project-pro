using System.Globalization;
using System.Runtime.CompilerServices;
using Visit.Application.Language;

namespace Visit.Tests;

internal static class RussianCulture
{
    /// <summary>Программа работает в русской культуре, тесты проверяют те же тексты. VISIT_LANGUAGE=kk или en прогоняет их при другом языке окна.</summary>
    [ModuleInitializer]
    internal static void Set()
    {
        Tr.Use(Environment.GetEnvironmentVariable("VISIT_LANGUAGE"));
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
    }
}
