using System;
using System.Text.RegularExpressions;

namespace PowerDesk.Safety
{
    public sealed class Redactor
    {
        private const string Mask = "███";
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        // Consume the line suffix so spaces, escaped backslashes and private file names
        // cannot expose a fragment of a path or network name.
        private static readonly Regex Profile = new Regex(
            @"(?:[A-Z]:[\\/]+|(?<![^\s\\/:""<>])[^\s\\/:""<>]*~[0-9]+(?=[\\/.\s""<>]|$))[^\r\n]*",
            Options | RegexOptions.Multiline, TimeSpan.FromMilliseconds(500));
        private static readonly Regex SsidElement = new Regex(
            @"<(?:[\w.-]+:)?SSID(?:\s[^>]*)?>[\s\S]*?(?:</(?:[\w.-]+:)?SSID\s*>|\z)", Options, TimeSpan.FromMilliseconds(500));
        private static readonly Regex EnvironmentData = new Regex(
            @"(?:\\\\[^\\\s]+\\|%[A-Z_][\w()]*%|\$\{?env:[\w()]+\}?|(?<!\w)(?:USERPROFILE|HOMEPATH|HOMEDRIVE|HOMESHARE|USERNAME|COMPUTERNAME|LOCALAPPDATA|APPDATA|TEMP|TMP|USERDOMAIN(?:_ROAMINGPROFILE)?|LOGONSERVER|ONEDRIVE(?:COMMERCIAL|CONSUMER)?|PATH)\s*[:=])[^\r\n]*",
            Options, TimeSpan.FromMilliseconds(500));
        private static readonly Regex Network = new Regex(
            @"(?<![A-Z0-9])(?:SSID(?:[ \t_-]*(?:name|名称))?(?:[ \t]*\d+)?|Wi-?Fi[ \t]*(?:名称|名|name)|(?:无线)?网络名称)[ \t""']*(?:[:=：>]\s*|[ \t]+)" +
            @"(?:""(?:\\[\s\S]|[^""\\])*(?:""|\\?\z)|'(?:\\[\s\S]|[^'\\])*(?:'|\\?\z))?" +
            @"[^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*",
            Options, TimeSpan.FromMilliseconds(500));
        private static readonly Lazy<Redactor> Current =
            new Lazy<Redactor>(() => new Redactor(Environment.UserName, Environment.MachineName));
        private readonly Regex identities;

        public Redactor(string user, string host)
        {
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("Both identities are required.");
            string first = user.Length >= host.Length ? user : host;
            string second = first == user ? host : user;
            identities = new Regex(Regex.Escape(first) + "|" + Regex.Escape(second),
                Options, TimeSpan.FromMilliseconds(500));
        }

        public static Redactor ForCurrentUser()
        {
            return Current.Value;
        }

        // Only pass allowlisted descriptions here. Raw XML, process output and
        // exception messages are discarded before crossing this boundary.
        public static string SafeText(string text)
        {
            try { return ForCurrentUser().Redact(text); }
            catch (Exception) { return Mask; }
        }

        // Only bounded, single-line labels cross the process boundary. Drop
        // paths, command lines, network labels and free-form reasons in full.
        internal static string Label(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "未知";
            if (text.Length > 160 || !Regex.IsMatch(text, @"\A[\p{L}\p{N} .,_()+#&®™\-]+\z") ||
                Regex.IsMatch(text, @"SSID|Wi-?Fi|网络名称", Options)) return Mask;
            return SafeText(text);
        }

        internal static string OwnerLabel(string text)
        {
            if (text == null) return "未知";
            int last = text.LastIndexOfAny(new[] { '\\', '/' });
            if (last >= 0)
            {
                string leaf = text.Substring(last + 1);
                if (!Regex.IsMatch(leaf, @"\A[\p{L}\p{N}_.\-]{1,80}\.(exe|sys)\z", Options)) return Mask;
                return Label(leaf);
            }
            return Label(text);
        }

        public string Redact(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            try
            {
                string text = SsidElement.Replace(input, Mask);
                text = Network.Replace(text, Mask);
                return identities.Replace(EnvironmentData.Replace(Profile.Replace(text, Mask), Mask), Mask);
            }
            catch (RegexMatchTimeoutException) { return Mask; }
        }
    }
}
