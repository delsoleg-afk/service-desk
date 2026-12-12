// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class Locale
{
    private const string Settings = @"Software\InfoAzi\Cleaner";
    private const string Language = "Language";
    private static readonly Lazy<Dictionary<string, string>> EnglishText =
        new Lazy<Dictionary<string, string>>(ReadEnglish);
    private static readonly Lazy<List<ReportRule>> EnglishReport =
        new Lazy<List<ReportRule>>(ReadReportRules);
    private static volatile bool englishSelected = InitialLanguage();
    internal static bool English { get { return englishSelected; } }

    internal static void SetEnglish(bool english, bool remember = true)
    {
        englishSelected = english;
        if (!remember) return;
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Settings))
                key.SetValue(Language, english ? "en" : "it", RegistryValueKind.String);
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
    }

    private static bool InitialLanguage()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Settings))
            {
                string saved = key == null ? null : key.GetValue(Language) as string;
                if (saved == "en" || saved == "it") return saved == "en";
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "it";
    }

    internal static string Text(string italian)
    {
        string english;
        return English && italian != null && EnglishText.Value.TryGetValue(italian, out english) ? english : italian;
    }

    internal static string Report(string text)
    {
        if (!English || string.IsNullOrEmpty(text)) return text;
        return string.Join(Environment.NewLine, Array.ConvertAll(
            text.Replace("\r\n", "\n").Split('\n'), TranslateLine));
    }

    private static string TranslateLine(string line)
    {
        string english;
        if (EnglishText.Value.TryGetValue(line, out english)) return english;
        foreach (var rule in EnglishReport.Value)
        {
            Match match = rule.Pattern.Match(line);
            if (match.Success)
                return Regex.Replace(rule.English, @"\{(\d+)\}", token => Text(match.Groups["p" + token.Groups[1].Value].Value));
        }
        return line;
    }

    private sealed class ReportRule
    {
        internal readonly Regex Pattern;
        internal readonly string English;

        internal ReportRule(string italian, string english)
        {
            string[] parts = Regex.Split(italian, @"\{(\d+)\}");
            string pattern = "^" + Regex.Escape(parts[0]);
            for (int i = 1; i < parts.Length; i += 2)
                pattern += "(?<p" + parts[i] + ">.*?)" + Regex.Escape(parts[i + 1]);
            Pattern = new Regex(pattern + "$", RegexOptions.CultureInvariant);
            English = english;
        }
    }

    private static List<ReportRule> ReadReportRules()
    {
        var rules = new List<ReportRule>();
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("InfoAzi.English.txt")))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int separator = line.IndexOf('|');
                if (line.StartsWith(">", StringComparison.Ordinal) && separator > 1)
                    rules.Add(new ReportRule(line.Substring(1, separator - 1), line.Substring(separator + 1)));
            }
        }
        return rules;
    }

    private static Dictionary<string, string> ReadEnglish()
    {
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("InfoAzi.English.txt");
        if (resource == null) return translations;
        using (var reader = new StreamReader(resource))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int separator = line.IndexOf('|');
                if (separator < 1 || line.StartsWith(">", StringComparison.Ordinal)) continue;
                translations.Add(Unescape(line.Substring(0, separator)), Unescape(line.Substring(separator + 1)));
            }
        }
        return translations;
    }

    private static string Unescape(string text)
    {
        return text.Replace("\\n", "\n").Replace("\\r", "\r");
    }
}
