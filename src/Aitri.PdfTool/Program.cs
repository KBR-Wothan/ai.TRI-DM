using System;
using System.IO;
using Aitri;

// PDF-Hilfsprozess von ai.TRI (aitri-pdftool): ein Auftrag über die Eingabe, die Antwort über die Ausgabe (PdfToolHost). Er öffnet keine
// Datei – die PDF kommt als Bytes im Auftrag – und braucht deshalb keine Plattform. Bibliotheken, die auf die Konsole schreiben, dürfen die
// Antwort nicht stören: Console.Out/Error laufen ins Leere, die Antwort geht direkt auf den Strom der Standardausgabe.
Console.SetOut(TextWriter.Null);
Console.SetError(TextWriter.Null);
using Stream input = Console.OpenStandardInput();
using Stream output = Console.OpenStandardOutput();
return await PdfToolHost.RunAsync(input, output);
