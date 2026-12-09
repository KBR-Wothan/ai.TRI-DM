using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Verlauf der besuchten Ordner eines Tabs (zurück/vor), höchstens <see cref="MaxEntries"/>.</summary>
    public sealed class NavHistory
    {
        public const int MaxEntries = 50;

        readonly StringComparer _cmp;
        readonly List<string> _items = new();
        int _index = -1;

        public NavHistory(StringComparer? cmp = null) => _cmp = cmp ?? StringComparer.OrdinalIgnoreCase;

        public bool CanBack => _index > 0;
        public bool CanForward => _index >= 0 && _index < _items.Count - 1;
        public int Count => _items.Count;

        /// <summary>Merkt einen neu besuchten Ordner; alles "vor" dem aktuellen Eintrag entfällt. Derselbe Ordner zweimal hintereinander zählt einmal.</summary>
        public void Visit(string path)
        {
            if (_index >= 0 && _cmp.Equals(_items[_index], path)) return;
            if (_index < _items.Count - 1) _items.RemoveRange(_index + 1, _items.Count - _index - 1);
            _items.Add(path);
            if (_items.Count > MaxEntries) _items.RemoveAt(0);
            _index = _items.Count - 1;
        }

        /// <summary>Geht einen Schritt zurück und liefert den Pfad; null, wenn es keinen gibt.</summary>
        public string? Back() => CanBack ? _items[--_index] : null;

        public string? Forward() => CanForward ? _items[++_index] : null;

        /// <summary>Der Pfad, den <see cref="Back"/> liefern würde, ohne den Verlauf zu bewegen.</summary>
        public string? PeekBack() => CanBack ? _items[_index - 1] : null;

        public string? PeekForward() => CanForward ? _items[_index + 1] : null;
    }
}
