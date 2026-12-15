using System.Text.RegularExpressions;

namespace AiroSharePlay.Core;

public sealed record ExtractedOtp(string Code, string Source);

/// <summary>
/// Extracts 4-8 digit One-Time Passwords (OTPs) from incoming SMS / app notifications
/// while rejecting phone numbers, dates, timestamps, and currency amounts.
/// </summary>
public static partial class OtpExtractor
{
    static readonly Regex KeywordOtpRegex = new(
        @"(?:\b(?:otp|one[- ]?time\s*(?:password|passcode|pin|code)|verification\s*code|verify(?:\s+with)?(?:\s+code)?|security\s*code|login\s*code|auth(?:entication)?\s*code|passcode|pin|mpin|cvv|code)\b[\s:#\-]*(?:is|=|as)?[\s:#\-]*)(?:[A-Za-z]{1,2}-)?(?<code>\d{4,8}|\d{3}[\s\-]\d{3})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex CodeBeforeKeywordRegex = new(
        @"(?<![\+\d$@₹€£])\b(?:[A-Za-z]{1,2}-)?(?<code>\d{4,8}|\d{3}[\s\-]\d{3})\b(?=[\s,.]*is\s+(?:your|the)\b[^\n\r]{0,36}\b(?:otp|code|pin|passcode|verification|login|whatsapp|google|apple|telegram|instagram|facebook|security)\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex CurrencyBeforeRegex = new(
        @"(?:rs\.?|inr|usd|\$|€|£|₹)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ExtractedOtp? TryExtract(string? title, string? message, string? appName = null)
    {
        var combined = $"{title} {message}".Trim();
        if (string.IsNullOrWhiteSpace(combined)) return null;

        var m = KeywordOtpRegex.Match(combined);
        if (m.Success && TryNormalizeOtp(m.Groups["code"].Value, combined, m.Groups["code"].Index, out var code))
        {
            var src = !string.IsNullOrWhiteSpace(title) ? title.Trim() : (appName ?? "OTP");
            return new ExtractedOtp(code, src);
        }

        var m2 = CodeBeforeKeywordRegex.Match(combined);
        if (m2.Success && TryNormalizeOtp(m2.Groups["code"].Value, combined, m2.Groups["code"].Index, out var code2))
        {
            var src = !string.IsNullOrWhiteSpace(title) ? title.Trim() : (appName ?? "OTP");
            return new ExtractedOtp(code2, src);
        }

        return null;
    }

    static bool TryNormalizeOtp(string raw, string fullText, int index, out string normalized)
    {
        normalized = new string(raw.Where(char.IsAsciiDigit).ToArray());
        if (normalized.Length is < 4 or > 8) return false;

        if (index > 0)
        {
            int start = Math.Max(0, index - 8);
            var prefix = fullText[start..index];
            if (prefix.EndsWith('+') || prefix.EndsWith(':') || CurrencyBeforeRegex.IsMatch(prefix))
                return false;
        }
        int endIdx = index + raw.Length;
        if (endIdx < fullText.Length && fullText[endIdx] == ':')
            return false;

        return true;
    }
}
