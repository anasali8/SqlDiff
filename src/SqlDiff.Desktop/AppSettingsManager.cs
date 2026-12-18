using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using SqlDiff.Core.Models;

namespace SqlDiff.Desktop;

public enum AppTheme
{
    Dark,
    Light
}

public enum AppLanguage
{
    English,
    Arabic
}

public sealed class UserPreferences
{
    public string Theme { get; set; } = nameof(AppTheme.Dark);
    public string Language { get; set; } = nameof(AppLanguage.English);
    public string TargetSqlVersion { get; set; } = nameof(SqlServerVersion.SqlServer2016OrLater);
}

internal static class AppSettingsManager
{
    private const string LocalizationPrefix = "Localization/Strings.";

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SqlDiff.Desktop",
        "settings.json");

    public static AppTheme CurrentTheme { get; private set; } = AppTheme.Dark;
    public static AppLanguage CurrentLanguage { get; private set; } = AppLanguage.English;
    public static SqlServerVersion CurrentTargetVersion { get; private set; } = SqlServerVersion.SqlServer2016OrLater;

    public static void InitializeFromSavedPreferences()
    {
        var prefs = LoadPreferences();

        var theme = Enum.TryParse<AppTheme>(prefs.Theme, ignoreCase: true, out var parsedTheme)
            ? parsedTheme
            : AppTheme.Dark;

        var language = Enum.TryParse<AppLanguage>(prefs.Language, ignoreCase: true, out var parsedLang)
            ? parsedLang
            : AppLanguage.English;

        CurrentTargetVersion = Enum.TryParse<SqlServerVersion>(prefs.TargetSqlVersion, ignoreCase: true, out var parsedVer)
            ? parsedVer
            : SqlServerVersion.SqlServer2016OrLater;

        ApplyTheme(theme, save: false);
        ApplyLanguage(language, save: false);
    }

    public static void SetTargetVersion(SqlServerVersion version)
    {
        CurrentTargetVersion = version;
        SavePreferences();
    }

    public static void ApplyTheme(AppTheme theme, bool save = true)
    {
        CurrentTheme = theme;
        var uri = new Uri(
            theme == AppTheme.Light ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml",
            UriKind.Relative);

        ReplaceDictionary(
            src => src.EndsWith("Theme.xaml", StringComparison.OrdinalIgnoreCase),
            uri);

        if (save)
            SavePreferences();
    }

    public static void ApplyLanguage(AppLanguage language, bool save = true)
    {
        CurrentLanguage = language;
        var uri = new Uri(
            language == AppLanguage.Arabic ? "Localization/Strings.ar.xaml" : "Localization/Strings.en.xaml",
            UriKind.Relative);

        ReplaceDictionary(
            src => src.StartsWith(LocalizationPrefix, StringComparison.OrdinalIgnoreCase),
            uri);

        if (save)
            SavePreferences();
    }

    public static string GetString(string key)
    {
        if (Application.Current?.TryFindResource(key) is string value)
            return value;
        return key;
    }

    public static string Format(string key, params object[] args)
    {
        var template = GetString(key);
        return args.Length == 0 ? template : string.Format(template, args);
    }

    private static void ReplaceDictionary(Func<string, bool> predicate, Uri newSource)
    {
        var merged = Application.Current?.Resources.MergedDictionaries;
        if (merged is null)
            return;

        var existing = merged.FirstOrDefault(d =>
            d.Source is not null &&
            predicate(d.Source.OriginalString));

        var replacement = new ResourceDictionary { Source = newSource };

        if (existing is not null)
        {
            var idx = merged.IndexOf(existing);
            merged[idx] = replacement;
        }
        else
        {
            merged.Add(replacement);
        }
    }

    private static UserPreferences LoadPreferences()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<UserPreferences>(json) ?? new UserPreferences();
            }
        }
        catch
        {
            // Fall back to defaults if settings file is missing or malformed
        }
        return new UserPreferences();
    }

    private static void SavePreferences()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var prefs = new UserPreferences
            {
                Theme = CurrentTheme.ToString(),
                Language = CurrentLanguage.ToString(),
                TargetSqlVersion = CurrentTargetVersion.ToString()
            };
            var json = JsonSerializer.Serialize(prefs, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore IO errors when persisting UI preferences
        }
    }
}
