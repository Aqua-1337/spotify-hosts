using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpotifyHostsTray
{
    sealed class LogView : ScrollText
    {
        const int GetFirstVisibleLine = 0xCE, LineScroll = 0xB6;
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        string revision;
        bool dragging;
        int topCharacter, originalWidth;

        internal LogView()
        {
            ReadOnly = true;
        }

        internal void BeginDragResize()
        {
            dragging = true;
            originalWidth = Width;
            topCharacter = GetFirstCharIndexFromLine(FirstLine);
        }
        internal void EndDragResize()
        {
            if (!dragging) return;
            dragging = false;
            if (Width != originalWidth && topCharacter >= 0)
                ScrollToLine(GetLineFromCharIndex(Math.Min(topCharacter,TextLength)));
        }

        internal int FirstLine { get { return SendMessage(Handle, GetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32(); } }
        internal void ScrollToLine(int target)
        {
            SendMessage(Handle, LineScroll, IntPtr.Zero, new IntPtr(target - FirstLine));
        }

        internal void RefreshFrom(ActivityLog log, bool reset)
        {
            if (dragging) return;
            try {
                string stamp = log.Revision;
                if (reset || revision != stamp) {
                    string text = log.NewestFirst();
                    ShowEntries(text.Length == 0 ? "Журнал пуст." : text, reset);
                    revision = stamp;
                }
            } catch (Exception e) { revision = null; Text = e.Message; }
        }

        internal void ShowEntries(string text, bool reset)
        {
            text = text.Replace("\r\n","\n");
            int first = reset ? 0 : FirstLine;
            int anchor = first > 0 ? GetFirstCharIndexFromLine(first) : 0;
            int start = SelectionStart, length = SelectionLength;
            string old = Text;
            if (old != text) Text = text;
            int delta = 0;
            if (!reset && (first > 0 || length > 0) && old.Length > 0) {
                // New events are prepended. Pruning or rotation can also shorten the tail.
                delta = text.EndsWith(old, StringComparison.Ordinal) ? text.Length - old.Length :
                    text.IndexOf(old.Substring(0, Math.Min(256, old.Length)), StringComparison.Ordinal);
                if (delta < 0) { reset = true; delta = 0; }
            }
            if (reset || (first == 0 && length == 0)) Select(0, 0);
            else Select(Math.Min(TextLength, start + delta), length);
            int target = reset || first == 0 ? 0 : GetLineFromCharIndex(Math.Min(TextLength, Math.Max(0, anchor) + delta));
            ScrollToLine(target);
        }
    }
}
