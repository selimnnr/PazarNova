namespace Kutuva.Application;

public static class CorrelationContext
{
    static readonly AsyncLocal<string?> CurrentId = new();

    public static string? Current
    {
        get => CurrentId.Value;
        set => CurrentId.Value = value;
    }

    public static string NormalizeOrCreate(string? incoming)
    {
        if (!string.IsNullOrWhiteSpace(incoming))
        {
            var trimmed = incoming.Trim();
            if (trimmed.Length is >= 8 and <= 64 && trimmed.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
                return trimmed;
        }
        return Guid.NewGuid().ToString("N");
    }
}
