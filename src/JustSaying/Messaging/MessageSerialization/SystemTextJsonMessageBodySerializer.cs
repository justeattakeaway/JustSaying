namespace JustSaying.Messaging.MessageSerialization;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
#if NET8_0_OR_GREATER
using System.Text.Json.Serialization.Metadata;
using System.Runtime.CompilerServices;
#endif

public static class SystemTextJsonMessageBodySerializer
{
    /// <summary>
    /// Gets the default JSON serializer options used by derived serializers.
    /// </summary>
    /// <remarks>
    /// These options include:
    /// <list type="bullet">
    /// <item><description>Ignoring null values when writing JSON.</description></item>
    /// <item><description>Case-insensitive property names when reading JSON.</description></item>
    /// <item><description>Populating get-only collection and object properties when reading JSON.</description></item>
    /// <item><description>Including public fields.</description></item>
    /// <item><description>Escaping only what JSON requires, rather than all non-ASCII and HTML-sensitive characters.</description></item>
    /// <item><description>Using a <see cref="JsonStringEnumConverter"/> for enum serialization (only when dynamic code is supported).</description></item>
    /// </list>
    /// These keep the wire format and binding close to the Newtonsoft.Json defaults used by JustSaying v8.
    /// To keep the same behaviour with a source-generated context, copy these options and set the resolver, for example
    /// <c>new JsonSerializerOptions(DefaultJsonSerializerOptions) { TypeInfoResolver = MyContext.Default }</c>, and
    /// declare the context with <c>[JsonSourceGenerationOptions(UseStringEnumConverter = true)]</c>. The
    /// <see cref="JsonStringEnumConverter"/> isn't added when dynamic code isn't supported (as under Native AOT), so
    /// without that setting enums are written as numbers, and the strings that reflection-based (JIT) producers
    /// send can't be read.
    /// <para>
    /// The instance is read-only, because it's shared: modifying it throws <see cref="InvalidOperationException"/>.
    /// A copy made with <see cref="JsonSerializerOptions(JsonSerializerOptions)"/> can be modified.
    /// </para>
    /// </remarks>
    public static JsonSerializerOptions DefaultJsonSerializerOptions { get; } = CreateDefaultJsonSerializerOptions();

    private static JsonSerializerOptions CreateDefaultJsonSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
            IncludeFields = true,

            // Message bodies are never embedded in HTML, so the default encoder's escaping of
            // non-ASCII and HTML-sensitive characters only inflates payloads (2-3x for non-Latin text).
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

#if NET8_0_OR_GREATER
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
#pragma warning disable IL3050
            options.Converters.Add(new JsonStringEnumConverter());
#pragma warning restore IL3050
        }
#else
        options.Converters.Add(new JsonStringEnumConverter());
#endif

        // The options are shared, so make them read-only: a change to them would leak into every serializer that
        // uses them. Making options read-only requires a resolver, so use the reflection-based one that
        // serialization falls back to anyway, unless reflection is disabled (as under Native AOT), where an empty
        // resolver keeps the reflection-based one from being rooted. Either way a copy that sets TypeInfoResolver
        // to a source-generated context replaces it.
#if NET8_0_OR_GREATER
        if (!JsonSerializer.IsReflectionEnabledByDefault)
        {
            options.TypeInfoResolver = JsonTypeInfoResolver.Combine();
            options.MakeReadOnly();
            return options;
        }

#pragma warning disable IL2026, IL3050
        options.MakeReadOnly(populateMissingResolver: true);
#pragma warning restore IL2026, IL3050
#else
        options.MakeReadOnly(populateMissingResolver: true);
#endif

        return options;
    }
}
