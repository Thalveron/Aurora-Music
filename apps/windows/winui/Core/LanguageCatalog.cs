using System;
using System.Collections.Generic;
using Aurora.WinUI.Services;

namespace Aurora.WinUI.Registry;

/// <summary>All interface languages reported by the last complete client.</summary>
public static class LanguageCatalog
{
    public static IReadOnlyList<LanguageOption> Options { get; set; } = Array.Empty<LanguageOption>();

    public static LanguageOption? Find(string name) =>
        System.Linq.Enumerable.FirstOrDefault(Options, option => option.Name == name);
}
