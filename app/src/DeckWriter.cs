using System;
using System.Linq;
using System.Threading;

namespace DeckPad;

/// <summary>
/// Sends pictures and brightness to the deck on a thread of its own. A page of pictures takes the deck a few hundredths
/// of a second, and presses should not wait for that. Only the newest request counts: flipping quickly through pages
/// goes straight to the last one. Pictures the deck already has are not sent again, except by Resend.
/// </summary>
internal sealed class DeckWriter
{
    readonly Deck deck;
    readonly object pending = new object();   // guards the requests below
    readonly object sending = new object();   // held while talking to the deck
    readonly AutoResetEvent work = new AutoResetEvent(false);

    bool start, keepAlive, resend;
    int brightness = -1;     // -1: nothing to send
    byte[][] pictures;       // null: nothing to send
    byte[][] onDeck = new byte[6][];   // what each key was last sent; only used while holding "sending"
    byte[][] wanted;                   // the six pictures last asked for; only used while holding "sending"

    public DeckWriter(Deck deck)
    {
        this.deck = deck;
        new Thread(Loop) { IsBackground = true, Name = "Deck writer" }.Start();
    }

    /// <summary>For a deck that was just plugged in or woke up: wakes and clears it. Older requests are dropped.</summary>
    public void Start(int percent)
    {
        lock (pending) { start = true; resend = false; brightness = percent; pictures = null; }
        work.Set();
    }

    public void SetBrightness(int percent)
    {
        lock (pending) brightness = percent;
        work.Set();
    }

    /// <summary>Shows these six pictures (JPEG, from Deck.EncodeKey).</summary>
    public void Show(byte[][] six)
    {
        lock (pending) pictures = six;
        work.Set();
    }

    public void KeepAlive()
    {
        lock (pending) keepAlive = true;
        work.Set();
    }

    /// <summary>
    /// Sends all six pictures once more, in case the deck lost one without telling: it can't be asked what it shows.
    /// Anything else that comes in goes first.
    /// </summary>
    public void Resend()
    {
        lock (pending) resend = true;
        work.Set();
    }

    /// <summary>Drops what is waiting, lets the picture being sent finish, then blanks the deck and lets go of it.</summary>
    public void ShutdownDeck()
    {
        lock (pending) { start = keepAlive = resend = false; brightness = -1; pictures = null; }
        bool mine = Monitor.TryEnter(sending, 1000);   // a deck that stopped answering must not keep DeckPad from closing
        try { deck.Shutdown(); }
        finally { if (mine) Monitor.Exit(sending); }
    }

    void Loop()
    {
        while (true)
        {
            work.WaitOne();
            try { while (SendPending()) { } }
            catch (Exception ex) { Log.Write("Deck writer: " + ex.Message); }
        }
    }

    bool SendPending()
    {
        lock (sending)
        {
            bool doStart, doKeepAlive, doResend;
            int level;
            byte[][] six;
            lock (pending)
            {
                (doStart, doKeepAlive, doResend, level, six) = (start, keepAlive, resend, brightness, pictures);
                start = keepAlive = resend = false;
                brightness = -1;
                pictures = null;
            }
            if (!doStart && !doKeepAlive && !doResend && level < 0 && six == null) return false;

            if (doStart)
            {
                onDeck = new byte[6][];
                wanted = null;
                deck.Wake();
            }
            if (level >= 0) deck.SetBrightness(level);
            if (doStart) deck.ClearAll();
            if (six != null) SendPictures(six);
            if (doKeepAlive) deck.KeepAlive();
            if (doResend) SendAgain();
            return true;
        }
    }

    void SendPictures(byte[][] six)
    {
        wanted = six;
        bool any = false;
        for (int i = 0; i < 6; i++)
        {
            if (onDeck[i] != null && onDeck[i].SequenceEqual(six[i])) continue;
            onDeck[i] = null;   // unknown until it has arrived whole
            if (!deck.SetKeyImage(i + 1, six[i])) return;
            onDeck[i] = six[i];
            any = true;
        }
        if (any && !deck.Refresh()) onDeck = new byte[6][];
    }

    void SendAgain()
    {
        if (wanted == null) return;
        for (int i = 0; i < 6; i++)
        {
            lock (pending)
            {
                // Something new came in: that first, then this from the start.
                if (start || brightness >= 0 || pictures != null) { resend = true; return; }
            }
            onDeck[i] = null;
            if (!deck.SetKeyImage(i + 1, wanted[i])) return;
            onDeck[i] = wanted[i];
        }
        if (!deck.Refresh()) onDeck = new byte[6][];
    }
}
