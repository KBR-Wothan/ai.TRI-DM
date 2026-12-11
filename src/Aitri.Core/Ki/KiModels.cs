using System.Collections.Generic;
using System.Text.Json;

namespace Aitri
{
    /// <summary>Ein Teil der Anfrage an die KI: Text oder Bild.</summary>
    public abstract record KiPart;

    public sealed record KiText(string Text) : KiPart;

    /// <summary>Ein Bild (PNG), z. B. eine Seite eines gescannten Belegs.</summary>
    public sealed record KiImage(byte[] Png) : KiPart;

    /// <summary>
    /// Eine Anfrage: Systemanweisung, Teile, das JSON-Schema der erwarteten Antwort und die Datenarten, die sie mitschickt
    /// (danach richtet sich die Zustimmung – <see cref="Sends"/> muss alles nennen, was in den Teilen steckt).
    /// </summary>
    public sealed record KiRequest(KiFeature Feature, string System, IReadOnlyList<KiPart> Parts, JsonElement Schema, KiData Sends);

    /// <summary>Verbrauch einer Anfrage. <see cref="InputTokens"/> zählt ohne die Tokens, die aus dem Cache gelesen wurden.</summary>
    public sealed record KiUsage(long InputTokens, long OutputTokens, long CacheReadTokens);

    /// <summary>
    /// Antwort des Anbieters: das JSON nach Schema oder null (Ablehnung oder unbrauchbare Antwort; dann steht in <see cref="Refusal"/> die übersetzte
    /// Meldung, bei einer Ablehnung mit Kategorie). <see cref="Model"/> ist das Modell, das geantwortet hat. <see cref="IsRefusal"/>: die KI hat
    /// abgelehnt (nicht nur unbrauchbar geantwortet); <see cref="RefusalCategory"/>: die Kategorie, die der Anbieter dazu nennt (oder null).
    /// </summary>
    public sealed record KiResult(JsonElement? Json, KiUsage Usage, string Model, string? Refusal, bool IsRefusal = false, string? RefusalCategory = null);
}
