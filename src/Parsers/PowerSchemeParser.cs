using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace PowerDesk.Parsers
{
    internal static class PowerSchemeParser
    {
        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private static readonly Regex Heading = new Regex(
            @"\A(?:-+|(?:Existing Power Schemes|现有电源(?:使用)?方案)\s*(?:[(（][^()（）]*[)）])?)\z", Options);
        private static readonly Regex Row = new Regex(
            @"\A(?:Power Scheme|电源(?:使用)?方案)\s*GUID\s*[:：]\s*([0-9a-f-]{36})(?:\s+\(.*\))?\s*(\*)?\z", Options);

        // Names are arbitrary display strings. Only compare the GUID column
        // and the active mark outside the parenthesized name.
        internal static bool Matches(TextReader output, Guid active, IEnumerable<Guid> expected)
        {
            try
            {
                HashSet<Guid> remaining = new HashSet<Guid>();
                foreach (Guid id in expected)
                    if (id == Guid.Empty || !remaining.Add(id) || remaining.Count > 1024) return false;
                if (!remaining.Contains(active)) return false;
                bool started = false;
                foreach (string line in PowerConfigText.Lines(output))
                {
                    if (!started && Heading.IsMatch(line)) continue;
                    started = true;
                    Match match = Row.Match(line);
                    Guid id;
                    if (!match.Success || !Guid.TryParseExact(match.Groups[1].Value, "D", out id) ||
                        !remaining.Remove(id) || match.Groups[2].Success != (active == id)) return false;
                }
                return remaining.Count == 0;
            }
            catch (Exception) { return false; }
        }
    }
}
