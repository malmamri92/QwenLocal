namespace QwenLocal.Services;

public static class TextLimiter
{
    public static string Limit(
        string? text,
        int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        if (text.Length <= maxChars)
            return text;

        return text[..maxChars] +
            "\n...[truncated to protect the model context window]";
    }
}
