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
            @"(?:[A-Z]:[\\/]+|\\Device\\|(?<![^\s\\/:""<>'(\[,;=])[^\s\\/:""<>'(\[,;=]*~[0-9]+(?=[\\/.\s""<>')\],;]|$))[^\r\n]*",
            Options | RegexOptions.Multiline, TimeSpan.FromMilliseconds(500));
        private static readonly Regex SsidElement = new Regex(
            @"<(?:[\w.-]+:)?SSID(?:\s[^>]*?)?/>|<(?:[\w.-]+:)?SSID(?:\s[^>]*)?>[\s\S]*?(?:</(?:[\w.-]+:)?SSID\s*>|\z)",
            Options, TimeSpan.FromMilliseconds(500));
        private static readonly Regex EnvironmentData = new Regex(
            @"(?:\\\\[^\\\s]+\\|%[A-Z_][\w()]*%|\$\{?env:[\w()]+\}?|(?<!\w)(?:USERPROFILE|HOMEPATH|HOMEDRIVE|HOMESHARE|USERNAME|COMPUTERNAME|LOCALAPPDATA|APPDATA|TEMP|TMP|USERDOMAIN(?:_ROAMINGPROFILE)?|LOGONSERVER|ONEDRIVE(?:COMMERCIAL|CONSUMER)?|PATH)\s*[:=])[^\r\n]*",
            Options, TimeSpan.FromMilliseconds(500));
        private static readonly Regex Network = new Regex(
            @"(?<![A-Z0-9])(?:SSID(?:[ \t_-]*(?:name|名称))?(?:[ \t]*\d+)?|Wi-?Fi[ \t]*(?:名称|名|name)|(?:无线)?网络名称)[ \t""']*(?:[:=：>]\s*|[ \t]+)" +
            @"(?:""(?:\\[\s\S]|[^""\\])*(?:""|\\?\z)|'(?:\\[\s\S]|[^'\\])*(?:'|\\?\z))?" +
            @"[^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*",
            Options, TimeSpan.FromMilliseconds(500));
        private static readonly Regex LabelNetwork = new Regex(
            @"(?<![A-Z0-9])(?:SSID|Wi-?Fi[ \t]*(?:名称|名|name)\b|(?:无线)?网络名称)",
            Options, TimeSpan.FromMilliseconds(500));
        private static readonly Lazy<Redactor> Current =
            new Lazy<Redactor>(() => new Redactor(Environment.UserName, Environment.MachineName));
        private readonly Regex identities;

        private static bool IsAsciiWord(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        }

        private static string IdentityPattern(string token)
        {
            string escaped = Regex.Escape(token);
            string prefix = IsAsciiWord(token[0]) ? @"(?<![A-Z0-9])" : "";
            string suffix = IsAsciiWord(token[token.Length - 1]) ? @"(?![A-Z0-9])" : "";
            return prefix + escaped + suffix;
        }

        public Redactor(string user, string host)
        {
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("Both identities are required.");
            string first = user.Length >= host.Length ? user : host;
            string second = first == user ? host : user;
            identities = new Regex(IdentityPattern(first) + "|" + IdentityPattern(second),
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
            return ForCurrentUser().LabelText(text, true);
        }

        // Local-only hardware FriendlyName check (never exported verbatim).
        internal static string HardwareLabel(string text)
        {
            return ForCurrentUser().LabelText(text, false);
        }

        internal string LabelText(string text, bool maskIdentity)
        {
            if (string.IsNullOrWhiteSpace(text)) return PowerDesk.Core.Strings.Get("Common.Unknown");
            if (text.Length > 160 || !Regex.IsMatch(text, @"\A[\p{L}\p{N} .,_()+#&®™\-]+\z") ||
                LabelNetwork.IsMatch(text)) return Mask;
            return maskIdentity ? Redact(text) : RedactStructural(text);
        }

        internal static string OwnerLabel(string text)
        {
            if (text == null) return PowerDesk.Core.Strings.Get("Common.Unknown");
            int last = text.LastIndexOfAny(new[] { '\\', '/' });
            if (last >= 0)
            {
                string leaf = text.Substring(last + 1);
                if (!Regex.IsMatch(leaf, @"\A[\p{L}\p{N}_.\-]{1,80}\.(exe|sys)\z", Options)) return Mask;
                return Label(leaf);
            }
            return Label(text);
        }

        internal string RedactStructural(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            try
            {
                string text = SsidElement.Replace(input, Mask);
                text = Network.Replace(text, Mask);
                return EnvironmentData.Replace(Profile.Replace(text, Mask), Mask);
            }
            catch (RegexMatchTimeoutException) { return Mask; }
        }

        public string Redact(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            try
            {
                return identities.Replace(RedactStructural(input), Mask);
            }
            catch (RegexMatchTimeoutException) { return Mask; }
        }
    }
}
