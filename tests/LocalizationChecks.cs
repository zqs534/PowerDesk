using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PowerDesk.Core;
using PowerDesk.Safety;

namespace PowerDesk.Tests
{
    internal static partial class Program
    {
        private static string[] Placeholders(string text)
        {
            return Regex.Matches(text, @"\{[0-9]+\}").Cast<Match>()
                .Select(m => m.Value).Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal).ToArray();
        }

        private static void CheckLocalization()
        {
            Check("L10n: zh-CN and en-US dictionaries have 100% key parity, non-empty values and aligned placeholders", delegate
            {
                string[] zhKeys = Strings.Keys(AppLanguage.ZhCn).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                string[] enKeys = Strings.Keys(AppLanguage.EnUs).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                Require(zhKeys.Length >= 150, "unexpectedly small dictionary");
                string[] onlyZh = zhKeys.Except(enKeys, StringComparer.Ordinal).ToArray();
                string[] onlyEn = enKeys.Except(zhKeys, StringComparer.Ordinal).ToArray();
                Require(onlyZh.Length == 0 && onlyEn.Length == 0,
                    "key mismatch onlyZh=" + string.Join(",", onlyZh) + " onlyEn=" + string.Join(",", onlyEn));
                foreach (string key in zhKeys)
                {
                    string zhVal = Strings.Get(AppLanguage.ZhCn, key);
                    string enVal = Strings.Get(AppLanguage.EnUs, key);
                    Require(!string.IsNullOrWhiteSpace(zhVal) && !string.IsNullOrWhiteSpace(enVal), "empty value for " + key);
                    string[] zp = Placeholders(zhVal);
                    string[] ep = Placeholders(enVal);
                    Require(zp.SequenceEqual(ep, StringComparer.Ordinal), "placeholder mismatch for " + key);
                }
            });

            Check("L10n: OS UI culture auto-matching defaults Chinese to zh-CN and others to en-US", delegate
            {
                Require(Strings.DefaultForCulture(new CultureInfo("zh-CN")) == AppLanguage.ZhCn, "zh-CN");
                Require(Strings.DefaultForCulture(new CultureInfo("zh-TW")) == AppLanguage.ZhCn, "zh-TW");
                Require(Strings.DefaultForCulture(new CultureInfo("zh-Hans")) == AppLanguage.ZhCn, "zh-Hans");
                Require(Strings.DefaultForCulture(new CultureInfo("en-US")) == AppLanguage.EnUs, "en-US");
                Require(Strings.DefaultForCulture(new CultureInfo("fr-FR")) == AppLanguage.EnUs, "fr-FR");
                Require(Strings.DefaultForCulture(new CultureInfo("ja-JP")) == AppLanguage.EnUs, "ja-JP");
                Require(Strings.DefaultForCulture(null) == AppLanguage.EnUs, "null");
            });

            Check("L10n: language preference persistence and fail-safe fallback on missing/corrupted config", delegate
            {
                string dir = Folder();
                string cfg = Path.Combine(dir, "language.cfg");
                CultureInfo zh = new CultureInfo("zh-CN");
                CultureInfo en = new CultureInfo("en-US");
                // Missing file falls back to OS UI culture
                Require(Strings.LoadLanguage(cfg, zh) == AppLanguage.ZhCn, "missing zh");
                Require(Strings.LoadLanguage(cfg, en) == AppLanguage.EnUs, "missing en");
                // Save and reload both languages
                Require(Strings.SaveLanguage(cfg, AppLanguage.EnUs), "save en");
                Require(Strings.LoadLanguage(cfg, zh) == AppLanguage.EnUs, "reload en");
                Require(Strings.SaveLanguage(cfg, AppLanguage.ZhCn), "save zh");
                Require(Strings.LoadLanguage(cfg, en) == AppLanguage.ZhCn, "reload zh");
                // Corrupted / invalid / binary / oversized configs fail safe to fallback culture
                File.WriteAllText(cfg, "", Encoding.UTF8);
                Require(Strings.LoadLanguage(cfg, en) == AppLanguage.EnUs, "empty");
                File.WriteAllText(cfg, "fr-FR\n", Encoding.UTF8);
                Require(Strings.LoadLanguage(cfg, zh) == AppLanguage.ZhCn, "invalid tag");
                File.WriteAllBytes(cfg, new byte[] { 0xFF, 0xFE, 0x00, 0xD8 });
                Require(Strings.LoadLanguage(cfg, en) == AppLanguage.EnUs, "invalid utf8");
                File.WriteAllText(cfg, new string('x', 200), Encoding.UTF8);
                Require(Strings.LoadLanguage(cfg, zh) == AppLanguage.ZhCn, "oversized");
                // Invalid path fails gracefully without throwing
                Require(!Strings.SaveLanguage("", AppLanguage.EnUs), "empty path save");
            });

            Check("L10n: bilingual diagnostic exports preserve JSON schema and localize Markdown cleanly", delegate
            {
                AppLanguage previous = Strings.Current;
                try
                {
                    Diagnostics d = new Diagnostics
                    {
                        Batteries = new[] { new BatteryInfo { Name = "Pack1", DesignCapacityMWh = 50000, FullChargeCapacityMWh = 45000 } },
                        Sessions = Study("en"),
                        Requests = new[] { new PowerRequest { Kind = RequestKind.System, OwnerKind = RequestOwner.Process, Owner = "App.exe" } },
                        Armed = new[] { "USB Keyboard" },
                        Wake = new WakeHistory { Count = 1, SourceCount = 1, Sources = new[] { "Device" } },
                        Events = new[] { new PowerEvent { Id = 507, Time = DateTimeOffset.UtcNow } }
                    };
                    Redactor r = new Redactor("pc", "DESK");
                    Strings.SetLanguage(AppLanguage.ZhCn, false);
                    string mdZh = d.Render(false, r);
                    string jsZh = d.Render(true, r);
                    Require(mdZh.StartsWith("# PowerDesk 脱敏诊断") && mdZh.Contains("## 电池健康"), "zh md");
                    Strings.SetLanguage(AppLanguage.EnUs, false);
                    string mdEn = d.Render(false, r);
                    string jsEn = d.Render(true, r);
                    Require(mdEn.StartsWith("# PowerDesk Redacted Diagnostics") && mdEn.Contains("## Battery Health"), "en md");
                    Require(jsZh == jsEn && jsEn.Contains("\"batteries\":[") && jsEn.Contains("\"sessions\":["), "json invariant");
                    // Also check policy models localize without changing Canonical/Fingerprint
                    PowerDiff diff = new PowerDiff(Original, Preset.All[0], 100, null);
                    Strings.SetLanguage(AppLanguage.ZhCn, false);
                    string fpZh = diff.Fingerprint;
                    string descZh = diff.Describe(null, false);
                    Strings.SetLanguage(AppLanguage.EnUs, false);
                    string fpEn = diff.Fingerprint;
                    string descEn = diff.Describe(null, false);
                    Require(fpZh == fpEn && descZh.Contains("最大处理器状态") && descEn.Contains("Max Processor State"), "diff fp invariant");
                }
                finally { Strings.SetLanguage(previous, false); }
            });

            Check("Goal 3: SleepAdvisor returns factual bilingual guidance by offender type and null for normal sessions", delegate
            {
                AppLanguage previous = Strings.Current;
                try
                {
                    SleepSession normal = new SleepSession
                    {
                        Duration = TimeSpan.FromHours(8), EnergyChangePercent = -2, DripsPercent = 95
                    };
                    Require(SleepAdvisor.Advise(null) == null && SleepAdvisor.Advise(normal) == null, "normal session flagged");
                    string[] types = { "Networking", "Device", "Driver", "Process", "Service", "Activator", "Processor", "Other" };
                    foreach (AppLanguage lang in new[] { AppLanguage.ZhCn, AppLanguage.EnUs })
                    {
                        Strings.SetLanguage(lang, false);
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        foreach (string type in types)
                        {
                            SleepSession s = new SleepSession
                            {
                                Duration = TimeSpan.FromHours(2), EnergyChangePercent = -3, DripsPercent = 65
                            };
                            s.Offenders.Add(new Offender { Name = "Sample", Type = type, ActivePercent = 20, ActiveTime = TimeSpan.FromMinutes(24) });
                            string advice = SleepAdvisor.Advise(s);
                            Require(!string.IsNullOrWhiteSpace(advice), "empty advice for " + type);
                            seen.Add(advice);
                        }
                        Require(seen.Count >= 5, "categories collapsed");
                        SleepSession drainOnly = new SleepSession { Duration = TimeSpan.FromHours(2), EnergyChangePercent = -3, DripsPercent = 90 };
                        SleepSession dripsOnly = new SleepSession { Duration = TimeSpan.FromHours(2), EnergyChangePercent = -0.5, DripsPercent = 70 };
                        Require(SleepAdvisor.Advise(drainOnly) != SleepAdvisor.Advise(dripsOnly), "drain vs drips generic");
                    }
                }
                finally { Strings.SetLanguage(previous, false); }
            });

            Check("L10n: UTF-8 BOM language.cfg and SleepAdvisor null/empty/Chinese edge inputs", delegate
            {
                AppLanguage previous = Strings.Current;
                try
                {
                    string cfg = Path.Combine(Folder(), "language.cfg");
                    CultureInfo zh = new CultureInfo("zh-CN");
                    CultureInfo en = new CultureInfo("en-US");
                    byte[] bom = { 0xEF, 0xBB, 0xBF };
                    File.WriteAllBytes(cfg, bom.Concat(Encoding.UTF8.GetBytes("en-US\n")).ToArray());
                    Require(Strings.LoadLanguage(cfg, zh) == AppLanguage.EnUs, "BOM en-US");
                    File.WriteAllBytes(cfg, bom.Concat(Encoding.UTF8.GetBytes("zh-CN\r\n")).ToArray());
                    Require(Strings.LoadLanguage(cfg, en) == AppLanguage.ZhCn, "BOM zh-CN");

                    Strings.SetLanguage(AppLanguage.EnUs, false);
                    SleepSession empty = new SleepSession { Duration = TimeSpan.FromHours(2), EnergyChangePercent = -3, DripsPercent = 70 };
                    Require(SleepAdvisor.Advise(empty) == Strings.Get("Advice.GenericBoth"), "empty offenders");
                    empty.Offenders.Add(null);
                    empty.Offenders.Add(new Offender { Name = "Sample", Type = null, ActivePercent = null });
                    Require(SleepAdvisor.Advise(empty) == Strings.Get("Advice.GenericBoth"), "null offender fields");
                    string[] zhTypes = { "设备", "驱动程序", "进程", "服务", "处理器", "网络", "激活器" };
                    var results = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string zhType in zhTypes)
                    {
                        SleepSession s = new SleepSession { Duration = TimeSpan.FromHours(2), EnergyChangePercent = -3, DripsPercent = 65 };
                        s.Offenders.Add(new Offender { Name = "Sample", Type = zhType, ActivePercent = 20 });
                        results.Add(SleepAdvisor.Advise(s));
                    }
                    Require(results.Count == 4, "expected 4 distinct Chinese offender guidance buckets");
                }
                finally { Strings.SetLanguage(previous, false); }
            });
        }
    }
}
