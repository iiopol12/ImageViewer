using System;
using System.Windows;
using ImageViewer.Models;

namespace ImageViewer.Services
{
    public class LanguageManager
    {
        private static LanguageManager? _instance;
        private static readonly object _lock = new();

    public static LanguageManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        _instance ??= new LanguageManager();
                    }
                }
                return _instance;
            }
        }

    public event EventHandler? LanguageChanged;

    public AppLanguage CurrentLanguage { get; private set; } = AppLanguage.ChineseSimplified;

    public void SetLanguage(AppLanguage language)
        {
            if (CurrentLanguage == language) return;

            CurrentLanguage = language;
            ApplyLanguage();
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Initialize(AppLanguage language)
        {
            CurrentLanguage = language;
            ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            var app = Application.Current;
            if (app == null) return;

            var cultureName = CurrentLanguage switch
            {
                AppLanguage.English => "en-US",
                AppLanguage.ChineseTraditional => "zh-TW",
                _ => "zh-CN"
            };

            ResourceDictionary? toRemove = null;
            foreach (var dict in app.Resources.MergedDictionaries)
            {
                if (dict.Source != null &&
                    (dict.Source.OriginalString.Contains("Strings.zh-CN") ||
                     dict.Source.OriginalString.Contains("Strings.en-US") ||
                     dict.Source.OriginalString.Contains("Strings.zh-TW")))
                {
                    toRemove = dict;
                    break;
                }
            }
            if (toRemove != null)
            {
                if (toRemove.Source!.OriginalString.Contains($"Strings.{cultureName}"))
                {
                    return;
                }

                app.Resources.MergedDictionaries.Remove(toRemove);
            }

            var newDict = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Resources/Strings.{cultureName}.xaml")
            };
            app.Resources.MergedDictionaries.Add(newDict);
        }

            public static string GetString(string key)
        {
            if (Application.Current?.TryFindResource(key) is string value)
            {
                return value;
            }
            return key;
        }

            public static string GetString(string key, params object[] args)
        {
            var format = GetString(key);
            try
            {
                return string.Format(format, args);
            }
            catch
            {
                return format;
            }
        }
    }
}
