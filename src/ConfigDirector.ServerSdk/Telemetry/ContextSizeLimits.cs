namespace ConfigDirector.Telemetry;

internal enum ContextSizeLimit
{
    Identifier,
    Name,
    Traits,
}

internal static class ContextSizeLimits
{
    private const int IdentifierMaximumCharacters = 256;
    private const int NameMaximumCharacters = 256;
    private const int TraitsMaximumJsonBytes = 65_536;

    internal static ContextSizeLimit? FirstSizeLimitPassedBy(Context context)
    {
        if (HasMoreCharactersThan(IdentifierMaximumCharacters, context.Id))
        {
            return ContextSizeLimit.Identifier;
        }

        if (HasMoreCharactersThan(NameMaximumCharacters, context.Name))
        {
            return ContextSizeLimit.Name;
        }

        if (HasMoreJsonBytesThan(TraitsMaximumJsonBytes, context.Traits))
        {
            return ContextSizeLimit.Traits;
        }

        return null;
    }

    internal static string InvalidContextReasonOf(ContextSizeLimit sizeLimit) =>
        sizeLimit switch
        {
            ContextSizeLimit.Identifier => "identifier-too-long",
            ContextSizeLimit.Name => "name-too-long",
            ContextSizeLimit.Traits => "traits-too-large",
            _ => throw new InvalidOperationException("The context size limit is not one the SDK knows."),
        };

    private static bool HasMoreCharactersThan(int maximumCharacters, string? text)
    {
        if (text is null)
        {
            return false;
        }

        var characters = 0;
        for (var index = 0; index < text.Length; index += char.IsSurrogatePair(text, index) ? 2 : 1)
        {
            characters++;
        }

        return characters > maximumCharacters;
    }

    private static bool HasMoreJsonBytesThan(int maximumBytes, TraitCollection traits)
    {
        try
        {
            return HttpEventReporter.SdkServerByteCountOfTraits(traits) > maximumBytes;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
