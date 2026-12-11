using System;
using System.IO;
using Aitri;

// Leseprozess von ai.TRI (aitri-docreader): Anfragen über die Eingabe, bis sie endet, die Antworten über die Ausgabe (DocumentReaderHost).
// Er öffnet keine Datei – ai.TRI liest sie über sein Dateisystem und schickt die Bytes in der Anfrage – und braucht deshalb keine Plattform;
// ai.TRI startet ihn abgeschottet. Bibliotheken, die auf die Konsole schreiben, dürfen die Antworten nicht stören: Console.Out/Error laufen
// ins Leere, die Antworten gehen direkt auf den Strom der Standardausgabe.
Console.SetOut(TextWriter.Null);
Console.SetError(TextWriter.Null);
using Stream input = Console.OpenStandardInput();
using Stream output = Console.OpenStandardOutput();
return await DocumentReaderHost.RunAsync(input, output);
