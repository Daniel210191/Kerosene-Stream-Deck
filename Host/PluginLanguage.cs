using System.Text.Json;

sealed record PluginLanguage(string Code, Dictionary<string,string> Text)
{
    public static PluginLanguage Load(string pluginRoot, string? info)
    {
        string requested = "en";
        if (!string.IsNullOrEmpty(info)) {
            try {
                using var doc = JsonDocument.Parse(info);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("application", out var app) &&
                    app.ValueKind == JsonValueKind.Object && app.TryGetProperty("language", out var lang) &&
                    lang.ValueKind == JsonValueKind.String)
                    requested = lang.GetString() ?? "en";
            } catch (JsonException) { }
        }
        var code = requested switch {
            "en" or "de" or "fr" or "es" or "ja" or "ko" or "zh_CN" or "zh_TW" => requested,
            _ => "en"
        };
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(pluginRoot, code + ".json")));
        var strings = file.RootElement.GetProperty("Localization").Deserialize<Dictionary<string,string>>()!;
        return new PluginLanguage(code, strings);
    }
}
