using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace ParserCore;

/// <summary>Small allowlisted interpreter. No scripts, reflection, network access or arbitrary code execution.</summary>
public static class EventExpressions
{
    private static readonly Dictionary<string, string[]> TimestampFormats = new(StringComparer.Ordinal)
    {
        ["yyyy-MM-dd HH:mm:ss"] = ["yyyy-MM-dd HH:mm:ss"],
        ["yyyy-MM-dd HH:mm:ss.SSS"] = ["yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss.FFFFFFF"],
        ["'\"'yyyy-MM-dd HH:mm:ss'\"'"] = ["\"yyyy-MM-dd HH:mm:ss\""],
        ["yyyy/MM/dd HH:mm:ss"] = ["yyyy/MM/dd HH:mm:ss"],
        ["yyyy/MM/dd HH:mm:ss.SSS"] = ["yyyy/MM/dd HH:mm:ss.fff", "yyyy/MM/dd HH:mm:ss.FFFFFFF"],
        ["MM/dd/yyyy HH:mm:ss"] = ["MM/dd/yyyy HH:mm:ss"],
        ["MM/dd/yyyy HH:mm:ss.SSS"] = ["MM/dd/yyyy HH:mm:ss.fff", "MM/dd/yyyy HH:mm:ss.FFFFFFF"],
        ["hh:mm:ss aa MM/dd/yyyy"] = ["hh:mm:ss tt MM/dd/yyyy", "h:mm:ss tt MM/dd/yyyy"],
        ["HH:mm MM/dd/yy"] = ["HH:mm MM/dd/yy"],
        ["dd/MMM/yyyy:HH:mm:ss Z"] = ["dd/MMM/yyyy:HH:mm:ss zzz", "dd/MMM/yyyy:HH:mm:ss zz"],
        ["dd/MMM/yyyy:HH:mm:ss"] = ["dd/MMM/yyyy:HH:mm:ss"],
        ["MMM dd HH:mm:ss"] = ["MMM dd HH:mm:ss", "MMM  d HH:mm:ss", "MMM d HH:mm:ss"],
        ["MMM  d HH:mm:ss"] = ["MMM  d HH:mm:ss", "MMM dd HH:mm:ss", "MMM d HH:mm:ss"],
        ["MMM dd HH:mm:ss yyyy"] = ["MMM dd HH:mm:ss yyyy", "MMM  d HH:mm:ss yyyy", "MMM d HH:mm:ss yyyy"],
        ["EEE MMM dd HH:mm:ss yyyy"] = ["ddd MMM dd HH:mm:ss yyyy", "ddd MMM  d HH:mm:ss yyyy", "ddd MMM d HH:mm:ss yyyy"],
        ["EEE, MMM d, ''yy"] = ["ddd, MMM d, 'yy"],
        ["yyyyMMdd'T'HHmmssSSS"] = ["yyyyMMdd'T'HHmmssfff"],
        ["yyyyMMddHHmmssSSSZ"] = ["yyyyMMddHHmmssfffzzz", "yyyyMMddHHmmssfffzz"],
        ["yyyyMMddHHmmss"] = ["yyyyMMddHHmmss"],
        ["yyyy-MM-dd"] = ["yyyy-MM-dd"],
        ["yyyy/MM/dd"] = ["yyyy/MM/dd"],
        ["MM/dd/yyyy"] = ["MM/dd/yyyy"],
        ["HH:mm:ss"] = ["HH:mm:ss"],
        ["HH:mm:ss.SSS"] = ["HH:mm:ss.fff", "HH:mm:ss.FFFFFFF"],
        ["yyyy-MM-dd'T'HH:mm:ss"] = ["yyyy-MM-dd'T'HH:mm:ss"],
        ["yyyy-MM-dd'T'HH:mm:ss'Z'"] = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
        ["yyyy-MM-dd'T'HH:mm:ss.SSS'Z'"] = ["yyyy-MM-dd'T'HH:mm:ss.fff'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
        ["yyyy-MM-dd'T'HH:mm:ss z"] = ["yyyy-MM-dd'T'HH:mm:ss"],
        ["yyyy-MM-dd'T'HH:mm:ss.SSS z"] = ["yyyy-MM-dd'T'HH:mm:ss.fff", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"],
        ["yyyy-MM-dd HH:mm:ss z"] = ["yyyy-MM-dd HH:mm:ss"],
        ["yyyy-MM-dd'T'HH:mm:ssX"] = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:sszz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
        ["yyyy-MM-dd'T'HH:mm:ssXXX"] = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
        ["yyyy-MM-dd'T'HH:mm:ss.SSSXXX"] = ["yyyy-MM-dd'T'HH:mm:ss.fffzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:sszzz"],
        ["yyyy-MM-dd'T'HH:mm:ss.SSSSSSSXXX"] = ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:sszzz"],
        ["yyyy-MM-dd'T'HH:mm:ssZ"] = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:sszz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
        ["yyyy-MM-dd'T'HH:mm:ss.SSSZ"] = ["yyyy-MM-dd'T'HH:mm:ss.fffzzz", "yyyy-MM-dd'T'HH:mm:ss.fffzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:sszzz"]
    };

    private static readonly Dictionary<string, string> ProtocolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "ICMP",
        ["2"] = "IGMP",
        ["4"] = "IPv4",
        ["6"] = "TCP",
        ["17"] = "UDP",
        ["41"] = "IPv6",
        ["47"] = "GRE",
        ["50"] = "ESP",
        ["51"] = "AH",
        ["58"] = "ICMPv6",
        ["89"] = "OSPF",
        ["132"] = "SCTP"
    };

    private static readonly Dictionary<string, string> TimeZoneAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UTC"] = "UTC",
        ["GMT"] = "UTC",
        ["Z"] = "UTC",
        ["EST"] = "America/New_York",
        ["EDT"] = "America/New_York",
        ["CST"] = "America/Chicago",
        ["CDT"] = "America/Chicago",
        ["MST"] = "America/Denver",
        ["MDT"] = "America/Denver",
        ["PST"] = "America/Los_Angeles",
        ["PDT"] = "America/Los_Angeles",
        ["CET"] = "Europe/Berlin",
        ["CEST"] = "Europe/Berlin",
        ["EET"] = "Europe/Bucharest",
        ["EEST"] = "Europe/Bucharest",
        ["BST"] = "Europe/London",
        ["IST"] = "Asia/Kolkata",
        ["JST"] = "Asia/Tokyo",
        ["AEST"] = "Australia/Sydney"
    };

    public static bool TryResolveTimeZone(string configured, out TimeZoneInfo? timeZone)
    {
        timeZone = null;
        if (string.IsNullOrWhiteSpace(configured))
        {
            timeZone = TimeZoneInfo.Utc;
            return true;
        }
        string raw = configured.Trim();
        if (raw.StartsWith("__stringConstant(", StringComparison.Ordinal) && raw.EndsWith(')'))
        {
            try
            {
                raw = Evaluate(raw, new Dictionary<string, string?>()) ?? "";
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
                return false;
            }
        }
        raw = raw.Trim();
        if (raw.Length == 0 || raw.Equals("UTC", StringComparison.OrdinalIgnoreCase) || raw.Equals("GMT", StringComparison.OrdinalIgnoreCase))
        {
            timeZone = TimeZoneInfo.Utc;
            return true;
        }
        if (TryParseFixedOffset(raw, out var fixedTz))
        {
            timeZone = fixedTz;
            return true;
        }
        if (TimeZoneAliases.TryGetValue(raw, out string? mapped))
            raw = mapped;
        if (TimeZoneInfo.TryFindSystemTimeZoneById(raw, out var found))
        {
            timeZone = found;
            return true;
        }
        return false;
    }

    private static bool TryParseFixedOffset(string text, out TimeZoneInfo? timeZone)
    {
        timeZone = null;
        string s = text;
        if (s.StartsWith("UTC", StringComparison.OrdinalIgnoreCase) || s.StartsWith("GMT", StringComparison.OrdinalIgnoreCase))
            s = s[3..];
        if (s.Length == 0)
            return false;
        var m = Regex.Match(s, @"\A([+-])(\d{1,2})(?::?(\d{2}))?\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!m.Success)
            return false;
        int sign = m.Groups[1].Value == "-" ? -1 : 1;
        int hours = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int minutes = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
        if (hours > 14 || minutes >= 60 || (hours == 14 && minutes > 0))
            return false;
        var offset = new TimeSpan(sign * hours, sign * minutes, 0);
        timeZone = TimeZoneInfo.CreateCustomTimeZone(text, offset, text, text);
        return true;
    }

    public static IReadOnlyList<string> Split(string text, char delimiter = ',')
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var parts = new List<string>();
        int depth = 0, start = 0;
        bool quoted = false, escaped = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (quoted && c == '\\')
            {
                escaped = true;
                continue;
            }
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (quoted)
                continue;
            if (c == '(')
                depth++;
            if (c == ')')
                depth--;
            if (depth < 0)
                throw new FormatException("Unbalanced expression.");
            if (c == delimiter && depth == 0)
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        if (quoted || escaped || depth != 0)
            throw new FormatException("Unbalanced expression.");
        parts.Add(text[start..].Trim());
        return parts;
    }

    private static string Literal(string value)
    {
        if (!value.StartsWith('"'))
            return value;
        if (value.Length < 2)
            throw new FormatException("Unterminated string.");
        var output = new StringBuilder();
        bool closed = false;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\')
            {
                if (i + 1 >= value.Length)
                    throw new FormatException("Unterminated string.");
                char next = value[++i];
                output.Append(next switch
                {
                    'n' => "\n",
                    'r' => "\r",
                    't' => "\t",
                    '"' => "\"",
                    '\\' => "\\",
                    _ => "\\" + next
                });
            }
            else if (c == '"')
            {
                if (i != value.Length - 1)
                    throw new FormatException("Unexpected characters after closing quote.");
                closed = true;
            }
            else
                output.Append(c);
        }
        if (!closed)
            throw new FormatException("Unterminated string.");
        return output.ToString();
    }

    public static string? Evaluate(string expression, IReadOnlyDictionary<string, string?> values, int depth = 0, TimeZoneInfo? timeZone = null)
    {
        if (depth > 32 || expression.Length > 16000)
            throw new FormatException("Expression limit exceeded.");
        string text = expression.Trim();
        if (text.Length == 0)
            return depth > 0 ? null : throw new FormatException("Empty expression.");
        if (text.StartsWith('"'))
            return Literal(text);
        if (!text.StartsWith("__", StringComparison.Ordinal))
        {
            if (values.TryGetValue(text, out var value))
                return value;
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number))
                return number.ToString(CultureInfo.InvariantCulture);
            throw new NotSupportedException("Unknown token/reference: " + text);
        }
        int open = text.IndexOf('(');
        if (open < 2 || !text.EndsWith(')'))
            throw new FormatException("Malformed operation: " + text);
        string operation = text[..open];
        var args = Split(text[(open + 1)..^1]);
        void Arity(int n)
        {
            if (args.Count != n)
                throw new FormatException($"{operation} expects {n} arguments.");
        }
        if (operation == "__stringConstant")
        {
            Arity(1);
            return Literal(args[0]);
        }
        if (operation is "__integerConstant" or "__longConstant")
        {
            Arity(1);
            return Convert(Literal(args[0]), operation == "__integerConstant" ? "Integer" : "Long", "");
        }
        var supported = new[]
        {
            "__concatenate", "__ifThenElse", "__oneOf", "__oneOfInteger", "__oneOfLong", "__oneOfAddress",
            "__safeToInteger", "__safeToLong", "__safeToDouble", "__safeToDate",
            "__toLowerCase", "__toUpperCase", "__stringTrim", "__stringReplace", "__replaceAll",
            "__regexToken", "__regexTokenNoWarning", "__regexTokenAsAddress", "__regexTokenAsInteger",
            "__getProtocolName", "__simpleMap", "__extractNTUser", "__extractNTDomain",
            "__stringToIPv6Address", "__hexStringToAddress", "__numberToAddress", "__getLongMACAddressByHexString",
            "__parseMultipleTimeStamp", "__useCurrentYear",
            "__createOptionalTimeStampFromString", "__createTimeStampFromString",
            "__createSafeLocalTimeStamp", "__createLocalTimeStampFromSecondsSinceEpoch", "__longToTimeStamp"
        };
        if (!supported.Contains(operation))
            throw new NotSupportedException("Unsupported operation: " + operation);
        var evaluated = args.Select(a => Evaluate(a, values, depth + 1, timeZone)).ToArray();
        string? first = evaluated.FirstOrDefault();
        switch (operation)
        {
            case "__concatenate":
                if (evaluated.Sum(v => v?.Length ?? 0) > 250000)
                    throw new FormatException("Output length limit exceeded.");
                return string.Concat(evaluated);
            case "__ifThenElse":
                Arity(4);
                bool matches = string.IsNullOrEmpty(evaluated[1])
                    ? string.IsNullOrEmpty(evaluated[0])
                    : string.Equals(evaluated[0], evaluated[1], StringComparison.Ordinal);
                return matches ? evaluated[2] : evaluated[3];
            case "__oneOf":
                return evaluated.FirstOrDefault(v => !string.IsNullOrEmpty(v));
            case "__oneOfInteger":
                return SafeNumber(evaluated.FirstOrDefault(v => !string.IsNullOrEmpty(v)), true);
            case "__oneOfLong":
                return SafeNumber(evaluated.FirstOrDefault(v => !string.IsNullOrEmpty(v)), false);
            case "__oneOfAddress":
                foreach (string? candidate in evaluated)
                {
                    if (TryParseValidIp(candidate, out string? parsedIp))
                        return parsedIp;
                }
                return null;
            case "__safeToInteger":
                Arity(1);
                return SafeNumber(first, true);
            case "__safeToLong":
                Arity(1);
                return SafeNumber(first, false);
            case "__safeToDouble":
                Arity(1);
                return first is not null && double.TryParse(first.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) && !double.IsInfinity(d)
                    ? d.ToString(CultureInfo.InvariantCulture)
                    : null;
            case "__toLowerCase":
                Arity(1);
                return first?.ToLowerInvariant();
            case "__toUpperCase":
                Arity(1);
                return first?.ToUpperInvariant();
            case "__stringTrim":
                Arity(1);
                return first?.Trim();
            case "__extractNTUser":
                Arity(1);
                return ExtractNtUser(first);
            case "__extractNTDomain":
                Arity(1);
                return ExtractNtDomain(first);
            case "__stringToIPv6Address":
                Arity(1);
                return first is not null && IPAddress.TryParse(first.Trim(), out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6
                    ? v6.ToString()
                    : null;
            case "__hexStringToAddress":
                Arity(1);
                return HexToAddress(first);
            case "__numberToAddress":
                Arity(1);
                return NumberToAddress(first);
            case "__getLongMACAddressByHexString":
                Arity(1);
                return MacHexToLong(first);
            case "__parseMultipleTimeStamp":
                if (evaluated.Length < 2)
                    throw new FormatException("At least one timestamp format is required.");
                bool anySupported = false;
                foreach (var format in evaluated.Skip(1))
                    try
                    {
                        return Convert(first, "TimeStamp", format ?? "", timeZone);
                    }
                    catch (FormatException) { anySupported = true; }
                    catch (NotSupportedException) { }
                if (!anySupported)
                    throw new NotSupportedException("No supported timestamp format was provided.");
                throw new FormatException("No supported timestamp format matched.");
            case "__useCurrentYear":
                Arity(1);
                return ApplyCurrentYear(first, timeZone);
            case "__createLocalTimeStampFromSecondsSinceEpoch":
                Arity(1);
                if (string.IsNullOrWhiteSpace(first))
                    return null;
                if (long.TryParse(first.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long secs))
                    return checked(secs * 1000L).ToString(CultureInfo.InvariantCulture);
                if (double.TryParse(first.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dsecs) && !double.IsNaN(dsecs) && !double.IsInfinity(dsecs))
                    return ((long)Math.Round(dsecs * 1000.0)).ToString(CultureInfo.InvariantCulture);
                return null;
            case "__longToTimeStamp":
                Arity(1);
                return SafeNumber(first?.Trim(), false);
            case "__regexToken":
            case "__regexTokenNoWarning":
                if (evaluated.Length is < 2 or > 3)
                    throw new FormatException($"{operation} expects 2 or 3 arguments.");
                return ApplyRegexToken(first, evaluated[1] ?? "", evaluated.Length == 3 ? evaluated[2] : null);
            case "__regexTokenAsAddress":
                if (evaluated.Length is < 2 or > 3)
                    throw new FormatException("__regexTokenAsAddress expects 2 or 3 arguments.");
                string? ipToken = ApplyRegexToken(first, evaluated[1] ?? "", evaluated.Length == 3 ? evaluated[2] : null);
                return TryParseValidIp(ipToken, out string? validIp) ? validIp : null;
            case "__regexTokenAsInteger":
                if (evaluated.Length is < 2 or > 3)
                    throw new FormatException("__regexTokenAsInteger expects 2 or 3 arguments.");
                string? intToken = ApplyRegexToken(first, evaluated[1] ?? "", evaluated.Length == 3 ? evaluated[2] : null);
                return SafeNumber(intToken?.Trim(), true);
            case "__stringReplace":
                Arity(3);
                if (first is null)
                    return null;
                string oldVal = evaluated[1] ?? "";
                string newVal = evaluated[2] ?? "";
                if (oldVal.Length == 0)
                    return first;
                string replaced = first.Replace(oldVal, newVal, StringComparison.Ordinal);
                if (replaced.Length > 250000)
                    throw new FormatException("Output length limit exceeded.");
                return replaced;
            case "__replaceAll":
                Arity(3);
                if (first is null)
                    return null;
                string rxPattern = evaluated[1] ?? "";
                string rxReplacement = evaluated[2] ?? "";
                if (rxPattern.Length > 16000)
                    throw new FormatException("Regex pattern exceeds length limit.");
                string rxReplaced = Regex.Replace(first, JavaRegexCompat.RewritePossessiveQuantifiers(rxPattern), rxReplacement, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
                if (rxReplaced.Length > 250000)
                    throw new FormatException("Output length limit exceeded.");
                return rxReplaced;
            case "__createOptionalTimeStampFromString":
                Arity(2);
                if (string.IsNullOrWhiteSpace(first))
                    return null;
                return Convert(first, "TimeStamp", evaluated[1] ?? "", timeZone);
            case "__createTimeStampFromString":
                Arity(2);
                return Convert(first, "TimeStamp", evaluated[1] ?? "", timeZone);
            case "__safeToDate":
            case "__createSafeLocalTimeStamp":
                Arity(2);
                if (string.IsNullOrWhiteSpace(first))
                    return null;
                try
                {
                    return Convert(first, "TimeStamp", evaluated[1] ?? "", timeZone);
                }
                catch (Exception ex) when (ex is FormatException or NotSupportedException)
                {
                    return null;
                }
            case "__getProtocolName":
                Arity(1);
                if (string.IsNullOrWhiteSpace(first))
                    return first;
                string trimmedProto = first.Trim();
                return ProtocolNames.TryGetValue(trimmedProto, out var protoName) ? protoName : trimmedProto;
            case "__simpleMap":
                if (evaluated.Length >= 2 && evaluated.Skip(1).All(a => a is not null && a.Contains('=')))
                {
                    if (first is null)
                        return null;
                    string? wildcardDefault = null;
                    foreach (string? pair in evaluated.Skip(1))
                    {
                        int eq = pair!.IndexOf('=');
                        string k = pair[..eq];
                        string v = pair[(eq + 1)..];
                        if (k == "*")
                            wildcardDefault = v;
                        else if (string.Equals(first, k, StringComparison.Ordinal))
                            return v;
                    }
                    return wildcardDefault;
                }
                if (evaluated.Length < 4 || evaluated.Length % 2 != 0)
                    throw new FormatException("__simpleMap expects (value, \"k1=v1\", ...) or (value, default, k1, v1, ...).");
                for (int i = 2; i < evaluated.Length; i += 2)
                    if (string.Equals(first, evaluated[i], StringComparison.Ordinal))
                        return evaluated[i + 1];
                return evaluated[1];
            default:
                throw new NotSupportedException(operation);
        }
    }

    private static bool TryParseValidIp(string? value, out string? canonical)
    {
        canonical = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        string trimmed = value.Trim();
        if (!IPAddress.TryParse(trimmed, out var ip))
            return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork && trimmed.Count(c => c == '.') != 3)
            return false;
        canonical = ip.ToString();
        return true;
    }

    private static string? ExtractNtUser(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string s = value.Trim();
        int slash = s.LastIndexOf('\\');
        if (slash >= 0)
            return slash + 1 < s.Length ? s[(slash + 1)..] : null;
        int at = s.IndexOf('@');
        if (at > 0)
            return s[..at];
        return s;
    }

    private static string? ExtractNtDomain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string s = value.Trim();
        int slash = s.IndexOf('\\');
        if (slash > 0)
            return s[..slash];
        int at = s.IndexOf('@');
        if (at > 0 && at + 1 < s.Length)
            return s[(at + 1)..];
        return null;
    }

    private static string? HexToAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string hex = value.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            hex = hex[2..];
        if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v4))
            return $"{(v4 >> 24) & 0xFF}.{(v4 >> 16) & 0xFF}.{(v4 >> 8) & 0xFF}.{v4 & 0xFF}";
        if (hex.Length == 32)
        {
            byte[] bytes = new byte[16];
            for (int i = 0; i < 16; i++)
                if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                    return null;
            return new IPAddress(bytes).ToString();
        }
        return null;
    }

    private static string? NumberToAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!long.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long raw) || raw < 0 || raw > uint.MaxValue)
            return null;
        uint v4 = (uint)raw;
        return $"{(v4 >> 24) & 0xFF}.{(v4 >> 16) & 0xFF}.{(v4 >> 8) & 0xFF}.{v4 & 0xFF}";
    }

    private static string? MacHexToLong(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string cleaned = new string(value.Where(c => c is not (':' or '-' or '.' or ' ')).ToArray());
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[2..];
        if (cleaned.Length != 12 || !long.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long mac))
            return null;
        return mac.ToString(CultureInfo.InvariantCulture);
    }

    private static string? ApplyCurrentYear(string? value, TimeZoneInfo? timeZone)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        int currentYear = DateTimeOffset.UtcNow.Year;
        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long epochMs))
        {
            var tz = timeZone ?? TimeZoneInfo.Utc;
            var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(epochMs), tz);
            int day = Math.Min(local.Day, DateTime.DaysInMonth(currentYear, local.Month));
            var adjustedLocal = new DateTime(currentYear, local.Month, day, local.Hour, local.Minute, local.Second, local.Millisecond, DateTimeKind.Unspecified);
            var adjusted = new DateTimeOffset(adjustedLocal, tz.GetUtcOffset(adjustedLocal));
            return adjusted.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        }
        return Convert(value, "TimeStamp", "MMM dd HH:mm:ss", timeZone);
    }

    private static string? ApplyRegexToken(string? value, string pattern, string? replacement)
    {
        if (value is null)
            return null;
        if (pattern.Length > 16000)
            throw new FormatException("Regex pattern exceeds length limit.");
        // Support sed-style s/pattern/replacement/ syntax when passed as 2nd argument.
        if (replacement is null && pattern.StartsWith("s/", StringComparison.Ordinal) && pattern.EndsWith('/') && pattern.Length > 3)
        {
            int sep = FindUnescapedSlash(pattern, 2);
            if (sep > 2 && sep < pattern.Length - 1)
            {
                string rxText = JavaRegexCompat.RewritePossessiveQuantifiers(pattern[2..sep]);
                string repText = pattern[(sep + 1)..^1];
                var sedRx = new Regex(rxText, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
                var sedMatch = sedRx.Match(value);
                return sedMatch.Success ? sedMatch.Result(repText) : null;
            }
        }
        var rx = new Regex(JavaRegexCompat.RewritePossessiveQuantifiers(pattern), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        var match = rx.Match(value);
        if (!match.Success)
            return null;
        if (replacement is not null)
            return match.Result(replacement);
        return match.Groups.Count > 1 ? match.Groups[1].Value : match.Value;
    }

    private static int FindUnescapedSlash(string text, int start)
    {
        bool escaped = false;
        for (int i = start; i < text.Length - 1; i++)
        {
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (text[i] == '\\')
                escaped = true;
            else if (text[i] == '/')
                return i;
        }
        return -1;
    }

    private static string? SafeNumber(string? value, bool integer)
    {
        if (value is null || !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ||
            integer && (number < int.MinValue || number > int.MaxValue))
            return null;
        return number.ToString(CultureInfo.InvariantCulture);
    }

    public static string? Convert(string? value, string type, string format, TimeZoneInfo? timeZone = null)
    {
        if (value is null)
            return null;
        switch (type)
        {
            case "":
            case "String":
                return value;
            case "Integer":
            case "Long":
                return SafeNumber(value, type == "Integer") ?? throw new FormatException($"Invalid {type}: {value}");
            case "Double":
                if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl) || double.IsNaN(dbl) || double.IsInfinity(dbl))
                    throw new FormatException($"Invalid Double: {value}");
                return dbl.ToString(CultureInfo.InvariantCulture);
            case "IPAddress":
                if (!TryParseValidIp(value, out string? ip))
                    throw new FormatException("Invalid IP address.");
                return ip;
            case "MacAddress":
                if (MacHexToLong(value) is null)
                    throw new FormatException("Invalid MAC address.");
                return value.Trim();
            case "RegexToken":
                return string.IsNullOrEmpty(format) ? value : ApplyRegexToken(value, format, null);
            case "TimeStamp":
            case "Date":
            case "Time":
                if (!TimestampFormats.TryGetValue(format, out var translated))
                    throw new NotSupportedException($"Unsupported {type} format: " + format);
                TimeZoneInfo? effectiveZone = timeZone;
                bool hasExplicitOffset = format.EndsWith("XXX", StringComparison.Ordinal) || format.EndsWith('Z') || format.EndsWith('X');
                string normalized = value.Trim();
                if (format.EndsWith(" z", StringComparison.Ordinal))
                {
                    int lastSpace = normalized.LastIndexOf(' ');
                    if (lastSpace <= 0)
                        throw new FormatException("Invalid timestamp: " + value);
                    string tzToken = normalized[(lastSpace + 1)..];
                    if (!TryResolveTimeZone(tzToken, out var namedTz) || namedTz is null)
                        throw new FormatException("Unknown timestamp time zone: " + tzToken);
                    effectiveZone = namedTz;
                    normalized = normalized[..lastSpace];
                    hasExplicitOffset = false;
                }
                if (hasExplicitOffset && !format.EndsWith("'Z'", StringComparison.Ordinal) && (normalized.EndsWith('Z') || normalized.EndsWith('z')))
                    normalized = normalized[..^1] + "+00:00";
                else if ((format.EndsWith('Z') || format.EndsWith('X')) && !format.EndsWith("'Z'", StringComparison.Ordinal) && normalized.Length >= 5 &&
                    normalized[^5] is '+' or '-' && normalized[^4..].All(char.IsAsciiDigit))
                    normalized = normalized[..^2] + ":" + normalized[^2..];
                if (!hasExplicitOffset && !format.EndsWith("'Z'", StringComparison.Ordinal) && effectiveZone is not null && effectiveZone != TimeZoneInfo.Utc)
                {
                    if (!DateTime.TryParseExact(normalized, translated, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDt))
                        throw new FormatException("Invalid timestamp: " + value);
                    var dto = new DateTimeOffset(localDt, effectiveZone.GetUtcOffset(localDt));
                    return dto.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                }
                if (!DateTimeOffset.TryParseExact(normalized, translated, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
                    throw new FormatException("Invalid timestamp: " + value);
                return time.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            default:
                throw new NotSupportedException("Unsupported token type: " + type);
        }
    }
}
