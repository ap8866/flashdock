namespace FlashDock.Studio;

public static class DecoderExamples
{
    public static string Read(string name = "thermometer.json")
    {
        using var stream = typeof(DecoderExamples).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing decoder resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
