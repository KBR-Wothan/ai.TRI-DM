using System;
using System.IO;
using Aitri;
using Aitri.Platform.Windows;

// Leseprozess von ai.TRI (aitri-docreader): eine Anfrage über die Eingabe, die Antwort über die Ausgabe (DocumentReaderHost).
// Bibliotheken, die auf die Konsole schreiben, dürfen die Antwort nicht stören: Console.Out/Error laufen ins Leere, die Antwort geht
// direkt auf den Strom der Standardausgabe.
if (!OperatingSystem.IsWindows()) return 3;   // Dateisystem für macOS/Linux kommt mit deren Plattform
Console.SetOut(TextWriter.Null);
Console.SetError(TextWriter.Null);
using Stream input = Console.OpenStandardInput();
using Stream output = Console.OpenStandardOutput();
return await DocumentReaderHost.RunAsync(input, output, new WinFileSystem());
