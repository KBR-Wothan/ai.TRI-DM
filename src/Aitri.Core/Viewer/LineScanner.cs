using System;

namespace Aitri
{
    /// <summary>
    /// Findet Zeilenanfänge in Rohbytes einer Textkodierung. Umbruch sind \r\n, \n und einzelnes \r; Zeilen über
    /// <c>maxLineChars</c> Zeichen werden gebrochen, nie mitten in einem UTF-8-Mehrbytezeichen oder UTF-16-Ersatzpaar.
    /// Gemeldet wird nur ein Anfang, hinter dem noch ein Zeichen folgt (kein leerer Schlussabschnitt nach dem letzten Umbruch).
    /// </summary>
    internal sealed class LineScanner
    {
        internal enum Kind { SingleByte, Utf8, Utf16Le, Utf16Be }

        readonly Kind _kind;
        readonly int _max;
        long _pending;        // Anfang der nächsten Zeile, noch nicht gemeldet; -1 = keiner
        bool _cr;             // letztes Zeichen war \r (ein folgendes \n gehört zum selben Umbruch)
        int _chars;           // UTF-16-Zeichen der aktuellen Zeile

        /// <summary>Vom Aufrufer (z. B. in <c>emit</c>) gesetzt: Scan beendet sich nach dem laufenden Zeichen.</summary>
        public bool Stop;

        public LineScanner(Kind kind, int maxLineChars, long firstLineStart)
        {
            _kind = kind;
            _max = Math.Max(1, maxLineChars);
            _pending = firstLineStart;
        }

        public static Kind KindOf(System.Text.Encoding e) => e.CodePage switch
        {
            65001 => Kind.Utf8,
            1200 => Kind.Utf16Le,
            1201 => Kind.Utf16Be,
            _ => Kind.SingleByte
        };

        /// <summary>Verarbeitet <paramref name="buf"/> (liegt ab <paramref name="bufOffset"/> in der Datei) und gibt die Zahl der verbrauchten Bytes zurück;
        /// ein unvollständiges Zeichen am Ende bleibt (außer bei <paramref name="eof"/>) unverbraucht.</summary>
        public int Scan(ReadOnlySpan<byte> buf, long bufOffset, bool eof, Action<long> emit)
        {
            var i = 0;
            while (i < buf.Length && !Stop)
            {
                int len, w = 1;
                var lf = false; var cr = false;
                switch (_kind)
                {
                    case Kind.SingleByte:
                        len = 1; lf = buf[i] == 10; cr = buf[i] == 13;
                        break;
                    case Kind.Utf8:
                    {
                        var b = buf[i];
                        if (b < 0xC0 || b >= 0xF8) { len = 1; lf = b == 10; cr = b == 13; break; }   // ASCII, Streuner oder ungültig
                        var need = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
                        var k = 1;
                        while (k < need)
                        {
                            if (i + k >= buf.Length)
                            {
                                if (!eof) return i;   // Folge reicht über das Pufferende: später weiter
                                break;
                            }
                            if ((buf[i + k] & 0xC0) != 0x80) break;
                            k++;
                        }
                        len = k;
                        if (k == 4) w = 2;
                        break;
                    }
                    default:
                    {
                        var le = _kind == Kind.Utf16Le;
                        if (i + 1 >= buf.Length)
                        {
                            if (!eof) return i;
                            len = 1; break;   // einzelnes Restbyte
                        }
                        int u = le ? buf[i] | buf[i + 1] << 8 : buf[i] << 8 | buf[i + 1];
                        len = 2;
                        if (u >= 0xD800 && u < 0xDC00)
                        {
                            if (i + 3 >= buf.Length)
                            {
                                if (!eof) return i;
                            }
                            else
                            {
                                int u2 = le ? buf[i + 2] | buf[i + 3] << 8 : buf[i + 2] << 8 | buf[i + 3];
                                if (u2 >= 0xDC00 && u2 < 0xE000) { len = 4; w = 2; }
                            }
                        }
                        lf = u == 10; cr = u == 13;
                        break;
                    }
                }

                var pos = bufOffset + i;
                if (lf || cr)
                {
                    if (lf && _cr)
                    {
                        _pending = pos + len;     // \r\n: der Anfang rückt hinter das \n
                        _cr = false;
                    }
                    else
                    {
                        Commit(emit);
                        _pending = pos + len;
                        _cr = cr;
                    }
                }
                else
                {
                    _cr = false;
                    if (_pending >= 0) Commit(emit);
                    else if (_chars > 0 && _chars + w > _max) { emit(pos); _chars = 0; }   // lange Zeile hier brechen
                    _chars += w;
                }
                i += len;
            }
            return i;
        }

        void Commit(Action<long> emit)
        {
            if (_pending < 0) return;
            var p = _pending;
            _pending = -1;
            _chars = 0;
            emit(p);
        }
    }
}
