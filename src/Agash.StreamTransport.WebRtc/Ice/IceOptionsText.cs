namespace Agash.StreamTransport.WebRtc.Ice;

internal static class IceOptionsText
{
    public static IceOptions Parse(string value)
    {
        IceOptions options = IceOptions.None;
        foreach (string token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            options |= token switch
            {
                "trickle" => IceOptions.Trickle,
                "ice2" => IceOptions.Ice2,
                "renomination" => IceOptions.Renomination,
                _ => IceOptions.None,
            };
        }

        return options;
    }

    public static string Format(IceOptions options) =>
        string.Join(
            ' ',
            new[]
            {
                (IceOptions.Trickle, "trickle"),
                (IceOptions.Ice2, "ice2"),
                (IceOptions.Renomination, "renomination"),
            }
                .Where(option => options.HasFlag(option.Item1))
                .Select(static option => option.Item2)
        );
}
