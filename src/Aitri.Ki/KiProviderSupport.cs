using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Gemeinsames der Anbieter: HTTP-Client, Antwort-JSON, Probeanfrage und verständliche Fehlermeldungen.</summary>
    static class KiProviderSupport
    {
        /// <summary>Längste Zeit für eine Anfrage samt Antwort (große Seitenbilder, langsame lokale Modelle).</summary>
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);

        /// <summary>
        /// HTTP-Client ohne eigenes Zeitlimit (das setzen die Anbieter je Anfrage); ohne <paramref name="handler"/> mit eigenem Verbindungs-Pool
        /// (<see cref="CreateHandler"/>). Ein übergebener Handler wird nicht mit freigegeben.
        /// </summary>
        public static HttpClient CreateHttp(HttpMessageHandler? handler)
            => handler == null
                ? new HttpClient(CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan }
                : new HttpClient(handler, false) { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>
        /// Verbindungs-Pool der Anbieter: Verbindungen werden regelmäßig erneuert (DNS-Wechsel), <b>Umleitungen nie befolgt</b> – .NET entfernt
        /// dabei nur <c>Authorization</c>, nicht <c>x-api-key</c>, und 307/308 schicken den Inhalt mit; eine Umleitung wird zur Meldung
        /// (<see cref="StatusError"/>). Proxy: der des Systems (Vorgabe von .NET).
        /// </summary>
        internal static SocketsHttpHandler CreateHandler() => new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false };

        public static string DisplayName(KiProviderConfig c) => string.IsNullOrWhiteSpace(c.Name) ? c.Id : c.Name;

        /// <summary>
        /// Der Antworttext als selbstständiges JSON (bleibt nach dem Freigeben des Dokuments gültig) – oder null, wenn er kein JSON ist.
        /// </summary>
        public static JsonElement? ParseJson(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.Clone();
            }
            catch (JsonException) { return null; }
        }

        public static string InvalidAnswer() => L.T("Die KI hat keine gültige Antwort im verlangten Format geliefert.");

        /// <summary>Meldung zu einer Ablehnung: fester Text, höchstens mit der Kategorie (<see cref="KiSafeMessage.Refused"/>).</summary>
        public static string Refused(string? category) => KiSafeMessage.Refused(category);

        /// <summary>Ergebnis einer Ablehnung: ohne JSON, mit Meldung, als Ablehnung gekennzeichnet und mit der Kategorie des Anbieters.</summary>
        public static KiResult Refusal(KiUsage usage, string model, string? category)
            => new(null, usage, model, Refused(category), IsRefusal: true, RefusalCategory: category);

        /// <summary>Kleinste Probeanfrage: verlangt nur <c>{"ok": true}</c> und schickt keine Daten des Benutzers.</summary>
        public static KiRequest TestRequest()
        {
            using var doc = JsonDocument.Parse(
                @"{""type"":""object"",""properties"":{""ok"":{""type"":""boolean""}},""required"":[""ok""],""additionalProperties"":false}");
            return new KiRequest(KiFeature.Palette, @"Answer with {""ok"": true}.", [new KiText(@"ok?")], doc.RootElement.Clone(), KiData.None);
        }

        /// <summary>
        /// <see cref="IKiProvider.TestAsync"/> für beide Anbieter, nachdem sie den Schlüssel geprüft haben: null nur, wenn die Antwort ein
        /// Objekt mit <c>ok</c> als Wahrheitswert ist (nach Schema); sonst die übersetzte Meldung (Anmeldung, Netz, Ablehnung, unbrauchbare
        /// Antwort). Ein Abbruch durch den Aufrufer bleibt eine Ausnahme. Jede Antwort (auch Ablehnung oder unbrauchbares JSON) meldet ihren
        /// Verbrauch an <paramref name="answered"/> – wie beim Senden über den <see cref="KiService"/> wird gebucht, was der Anbieter berechnet.
        /// </summary>
        public static async Task<string?> TestAsync(IKiProvider p, string model, CancellationToken ct, Action<string, KiUsage>? answered)
        {
            try
            {
                KiResult r = await p.SendAsync(TestRequest(), model, @"low", ct).ConfigureAwait(false);
                answered?.Invoke(string.IsNullOrEmpty(r.Model) ? model : r.Model, r.Usage ?? new KiUsage(0, 0, 0));
                bool ok = r.Json is { ValueKind: JsonValueKind.Object } j && j.TryGetProperty(@"ok", out JsonElement v)
                    && v.ValueKind is JsonValueKind.True or JsonValueKind.False;
                if (ok) return null;
                return r.Json == null ? r.Refusal ?? InvalidAnswer() : InvalidAnswer();
            }
            catch (KiBlockedException e) { return e.Message; }
            catch (HttpRequestException e) { return e.Message; }
        }

        /// <summary>Meldung des Verbindungstests, wenn der Anbieter einen Schlüssel braucht und keiner gespeichert ist (dann wird nichts gesendet).</summary>
        public static string NoKey(KiProviderConfig c) => L.F("Für {0} ist kein Schlüssel gespeichert.", DisplayName(c));

        /// <summary>Die Adresse als absolute http(s)-Adresse ohne abschließenden Schrägstrich – oder null, wenn sie das nicht ist.</summary>
        public static string? HttpUrl(string? s)
        {
            s = (s ?? "").Trim().TrimEnd('/');
            return Uri.TryCreate(s, UriKind.Absolute, out Uri? u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? s : null;
        }

        public static HttpRequestException InvalidAddress(KiProviderConfig c)
            => new(HttpRequestError.Unknown,
                L.F("Die Adresse von {0} ist ungültig: „{1}“ – bitte in den KI-Einstellungen prüfen.", DisplayName(c), c.BaseUrl ?? ""));

        /// <summary>Verständliche Meldung zu einem HTTP-Status des Anbieters; <paramref name="detail"/> ist die Fehlermeldung des Servers.</summary>
        public static HttpRequestException StatusError(KiProviderConfig c, string model, HttpStatusCode status, string? detail, Exception? inner)
        {
            string name = DisplayName(c);
            int code = (int)status;
            string message = code switch
            {
                // Umleitungen befolgt ai.TRI nicht (CreateHandler): der Schlüssel ginge mit an die andere Adresse
                >= 300 and < 400 => L.F("{0} leitet die Anfrage an eine andere Adresse um (Status {1}) – dem folgt ai.TRI nicht. "
                    + "Bitte die Adresse in den KI-Einstellungen prüfen.", name, code),
                401 => L.F("Der Schlüssel für {0} wurde abgelehnt – bitte in den KI-Einstellungen prüfen.", name),
                403 => L.F("Der Schlüssel für {0} hat keine Berechtigung für diese Anfrage.", name),
                404 => L.F("{0} kennt das Modell „{1}“ nicht, oder die Adresse ist falsch.", name, model),
                429 => L.F("{0} meldet zu viele Anfragen – bitte etwas später erneut versuchen.", name),
                >= 500 => L.F("{0} ist gerade gestört oder überlastet – bitte später erneut versuchen.", name),
                _ => string.IsNullOrWhiteSpace(detail)
                    ? L.F("{0} hat die Anfrage abgewiesen (Status {1}).", name, code)
                    : L.F("{0} hat die Anfrage abgewiesen: {1}", name, Shorten(detail)),
            };
            return new HttpRequestException(HttpRequestError.Unknown, message, inner, status);
        }

        public static HttpRequestException ConnectionError(KiProviderConfig c, Exception? inner)
        {
            string name = DisplayName(c);
            string message = c.StaysLocal() && !string.IsNullOrWhiteSpace(c.BaseUrl)
                ? L.F("Keine Verbindung zu {0} – läuft der Dienst unter {1}?", name, c.BaseUrl)
                : L.F("Keine Verbindung zu {0} – bitte die Netzverbindung prüfen.", name);
            return new HttpRequestException(HttpRequestError.ConnectionError, message, inner);
        }

        public static HttpRequestException TimeoutError(KiProviderConfig c, Exception? inner)
            => new(HttpRequestError.Unknown, L.F("{0} hat nicht rechtzeitig geantwortet.", DisplayName(c)), inner);

        /// <summary>Die Antwort ist keine Antwort der API (z. B. eine Webseite unter falscher Adresse) oder ihr fehlen Pflichtfelder.</summary>
        public static HttpRequestException UnreadableError(KiProviderConfig c, Exception? inner)
            => new(HttpRequestError.InvalidResponse, L.F("Die Antwort von {0} ließ sich nicht lesen.", DisplayName(c)), inner);

        static string Shorten(string s)
        {
            s = s.Trim();
            return s.Length <= 300 ? s : s[..300] + @"…";
        }
    }
}
