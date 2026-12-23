using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JustSaying.CloudEvents;

/// <summary>
/// CloudEvents 1.0 attribute rules shared by the <see cref="CloudEvent{T}"/> envelope and its serializer.
/// </summary>
internal static class CloudEventAttributes
{
    public const string SpecVersion = "1.0";

    // The envelope is JSON in a message body, never embedded in HTML, so the default encoder's HTML-safe
    // escaping would only obscure it: '+' in application/cloudevents+json would be written as \u002B,
    // and every non-ASCII character in the data, subject or extensions as a \u escape. The relaxed
    // encoder still escapes what JSON requires (quotes, backslashes and control characters).
    public static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // The CloudEvents 1.0 context attribute names, plus the JSON format's data members; everything else
    // at the top level of a structured-mode event is an extension attribute.
    public static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "specversion", "id", "source", "type", "time", "datacontenttype", "dataschema", "subject", "data", "data_base64",
    };

    // RFC 3339 `date-time`: a full date and time with an explicit offset. [0-9] rather than \d, which
    // also matches non-ASCII digits.
    private static readonly Regex Rfc3339 = new(
        "^([0-9]{4})-([0-9]{2})-([0-9]{2})[Tt]([0-9]{2}):([0-9]{2}):([0-9]{2})(?:\\.([0-9]+))?(?:([Zz])|([+-])([0-9]{2}):([0-9]{2}))$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Validates extension attributes for publishing: each name must be valid in CloudEvents 1.0 and
    /// not a spec-defined attribute, and each value must be set (an unset attribute is left out, never
    /// written as <c>null</c>).
    /// </summary>
    public static void ValidateExtensions(IReadOnlyDictionary<string, string> extensions, string parameterName)
    {
        foreach (var extension in extensions)
        {
            var name = extension.Key;

            if (!IsValidExtensionName(name))
            {
                throw new ArgumentException(
                    $"'{name}' is not a valid CloudEvents extension attribute name; names must consist of lowercase letters (a-z) and digits (0-9) only.",
                    parameterName);
            }

            if (Reserved.Contains(name))
            {
                throw new ArgumentException(
                    $"'{name}' is a CloudEvents context attribute, so it can't be used as an extension attribute name; set it through the CloudEvent<T> constructor instead.",
                    parameterName);
            }

            if (extension.Value is null)
            {
                throw new ArgumentException(
                    $"The CloudEvents extension attribute '{name}' has a null value; leave an unset attribute out rather than setting it to null.",
                    parameterName);
            }
        }
    }

    /// <summary>
    /// Parses an RFC 3339 timestamp. A value without an offset is rejected rather than being read in the
    /// machine's local time zone. A leap second (<c>:60</c>) is rejected too, as the CloudEvents SDK for
    /// .NET does: <see cref="DateTimeOffset"/> can't represent it, and reading it as a neighbouring
    /// instant would change the event's time.
    /// </summary>
    public static bool TryParseTime(string value, out DateTimeOffset time)
    {
        time = default;

        var match = Rfc3339.Match(value ?? string.Empty);
        if (!match.Success)
        {
            return false;
        }

        int Part(int group) => int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

        var offset = TimeSpan.Zero;
        if (!match.Groups[8].Success)
        {
            if (Part(11) > 59)
            {
                return false;
            }

            offset = new TimeSpan(Part(10), Part(11), 0);
            if (match.Groups[9].Value == "-")
            {
                offset = offset.Negate();
            }
        }

        // DateTimeOffset holds 100ns ticks, so finer digits (RFC 3339 allows any number) are truncated.
        var fraction = match.Groups[7].Success ? match.Groups[7].Value : string.Empty;
        var ticks = fraction.Length == 0
            ? 0
            : long.Parse(fraction.Length > 7 ? fraction.Substring(0, 7) : fraction.PadRight(7, '0'), NumberStyles.None, CultureInfo.InvariantCulture);

        try
        {
            time = new DateTimeOffset(Part(1), Part(2), Part(3), Part(4), Part(5), Part(6), offset).AddTicks(ticks);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            // An impossible date or time (month 13, hour 24, a leap second, an offset beyond ±14:00).
            return false;
        }
    }

    /// <summary>
    /// Determines whether an inbound event's <c>datacontenttype</c> describes JSON data, which is the
    /// only data the serializers read: a JSON media type as <see cref="JsonMediaType.IsJson"/> defines it
    /// (the same rule a publication's content type is held to), or no content type at all, which
    /// implies JSON in the CloudEvents JSON format.
    /// </summary>
    public static bool IsJsonContentType(string contentType)
        => string.IsNullOrEmpty(contentType) || JsonMediaType.IsJson(contentType);

    private static bool IsValidExtensionName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (c is not (>= 'a' and <= 'z') and not (>= '0' and <= '9'))
            {
                return false;
            }
        }

        return true;
    }
}
