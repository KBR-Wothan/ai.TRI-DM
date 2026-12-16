using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Aitri.Updates
{
    /// <summary>
    /// Prüft die Signatur eines Manifests: ECDSA P-256 mit SHA-256, Signatur als 64 Bytes r‖s (IEEE P1363), in der .sig-Datei Base64. Die
    /// öffentlichen Schlüssel sind ins Programm eingebaut (Ressource <c>update.release-keys.txt</c>, eine Zeile je Schlüssel: Base64 von X‖Y,
    /// je 32 Bytes; „#“ leitet einen Kommentar ein). Den privaten Schlüssel hat nur der Herausgeber (<c>tools\release-key.ps1</c>). Ist kein
    /// Schlüssel eingebaut, gibt es keine Updates aus dem Programm.
    /// </summary>
    public static class UpdateSignature
    {
        /// <summary>Höchstgröße der .sig-Datei in Bytes.</summary>
        public const int MaxBytes = 1024;

        const int PointBytes = 32;

        static readonly Lazy<IReadOnlyList<byte[]>> Embedded = new(LoadEmbedded);

        /// <summary>Die eingebauten öffentlichen Schlüssel (X‖Y); leer = Updates aus dem Programm sind nicht möglich.</summary>
        public static IReadOnlyList<byte[]> ReleaseKeys => Embedded.Value;

        static IReadOnlyList<byte[]> LoadEmbedded()
        {
            try
            {
                using Stream? s = typeof(UpdateSignature).Assembly.GetManifestResourceStream(@"update.release-keys.txt");
                if (s == null) return Array.Empty<byte[]>();
                using var r = new StreamReader(s, Encoding.UTF8);
                return ParseKeys(r.ReadToEnd());
            }
            catch (Exception)
            {
                // unlesbare Schlüsseldatei: kein Schlüssel, also keine Updates aus dem Programm (nie eine Ausnahme)
                return Array.Empty<byte[]>();
            }
        }

        /// <summary>Schlüsseldatei lesen: je Zeile Base64 von 64 Bytes; leere Zeilen und Kommentare (#) zählen nicht, ungültige Zeilen ebenso nicht.</summary>
        public static IReadOnlyList<byte[]> ParseKeys(string text)
        {
            var keys = new List<byte[]>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line[..hash].Trim();
                if (line.Length == 0) continue;
                try
                {
                    byte[] k = Convert.FromBase64String(line);
                    if (k.Length == 2 * PointBytes) keys.Add(k);
                }
                catch (Exception)
                {
                    // ungültige Zeile: kein Schlüssel
                }
            }
            return keys;
        }

        /// <summary>
        /// true, wenn <paramref name="signatureFile"/> (Inhalt der .sig-Datei: Base64, Leerraum erlaubt) eine gültige Signatur von
        /// <paramref name="manifest"/> mit einem der Schlüssel ist. Im Zweifel false: Ein Schlüssel, der sich nicht einlesen oder prüfen
        /// lässt, bestätigt nichts; außer bei null-Argumenten nie eine Ausnahme.
        /// </summary>
        public static bool Verify(byte[] manifest, byte[] signatureFile, IReadOnlyList<byte[]> keys)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            ArgumentNullException.ThrowIfNull(signatureFile);
            ArgumentNullException.ThrowIfNull(keys);
            if (signatureFile.Length == 0 || signatureFile.Length > MaxBytes) return false;
            byte[] sig;
            try
            {
                sig = Convert.FromBase64String(Encoding.ASCII.GetString(signatureFile).Trim());
            }
            catch (Exception)
            {
                return false;   // unlesbare Signatur: gilt nicht
            }
            if (sig.Length != 2 * PointBytes) return false;
            foreach (byte[] key in keys)
            {
                if (key.Length != 2 * PointBytes) continue;
                try
                {
                    using ECDsa ec = ECDsa.Create(new ECParameters
                    {
                        Curve = ECCurve.NamedCurves.nistP256,
                        Q = new ECPoint { X = key[..PointBytes], Y = key[PointBytes..] },
                    });
                    if (ec.VerifyData(manifest, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return true;
                }
                catch (Exception)
                {
                    // Schlüssel lässt sich nicht einlesen oder die Prüfung scheitert (z. B. Punkt nicht auf der Kurve: je nach
                    // Plattform CryptographicException oder PlatformNotSupportedException): dieser Schlüssel bestätigt nichts
                }
            }
            return false;
        }

        /// <summary>Base64 von X‖Y eines Schlüssels (für Tests und <c>release-key.ps1</c>-Gegenproben).</summary>
        public static string PublicKeyText(ECDsa key)
        {
            ECParameters p = key.ExportParameters(false);
            return Convert.ToBase64String([.. p.Q.X!, .. p.Q.Y!]);
        }
    }
}
