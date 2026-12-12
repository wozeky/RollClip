using System.Windows;

namespace RollClip.App;

internal static class EnglishUi
{
    public static string Choose(bool english, string turkish, string translation) => english ? translation : turkish;

    public static void ApplyLanguage(bool english)
    {
        var app = Application.Current;
        if (app is null)
            return;

        var targetPath = english ? "Localization/Strings.en.xaml" : "Localization/Strings.tr.xaml";
        var merged = app.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(dict =>
            dict.Source is { } source &&
            source.OriginalString.Contains("Localization/Strings.", StringComparison.OrdinalIgnoreCase));

        if (existing is not null &&
            existing.Source!.OriginalString.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
            return;

        var next = new ResourceDictionary { Source = new Uri(targetPath, UriKind.Relative) };
        if (existing is not null)
        {
            var index = merged.IndexOf(existing);
            merged[index] = next;
        }
        else
            merged.Insert(0, next);
    }
}
