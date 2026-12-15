using System;
using System.Collections.Generic;
using System.Linq;

namespace LuminaDB.Core.Admin
{
    /// <summary>Welcome tour navigation and first-open policy, independent of the shell or database.</summary>
    public sealed class WelcomeTour
    {
        public const int CardCount = 6;
        public int Position { get; private set; }
        public bool Finished { get; private set; }
        public bool CanGoBack => !Finished && Position > 0;
        public bool IsLast => Position == CardCount - 1;

        public static bool ShouldOffer(bool seen, bool offscreen, bool opensFile, IEnumerable<string> arguments) =>
            !seen && !offscreen && !opensFile && !(arguments ?? Enumerable.Empty<string>()).Any(a =>
                string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--smoke", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "--quit", StringComparison.OrdinalIgnoreCase));

        public void Back()
        {
            if (CanGoBack) Position--;
        }

        public void Advance()
        {
            if (Finished) return;
            if (IsLast) Finished = true;
            else Position++;
        }
    }
}
