using System;
using System.Linq;
using System.Threading;

namespace DeckPad;

/// <summary>
/// Sends pictures and brightness to the deck on a thread of its own. A page of pictures takes the deck a few hundredths
/// of a second, and presses should not wait for that. Only the newest request counts: flipping quickly through pages
/// goes straight to the last one. Pictures the deck already has are not sent again.
/// </summary>
internal sealed class DeckWriter
{
    readonly Deck deck;
    readonly object pending = new object();   // guards the requests below
    readonly object sending = new object();   // held while talking to the deck
    readonly AutoResetEvent work = new AutoResetEvent(false);

    bool start, keepAlive;
    int brightness = -1;     // -1: nothing to send
    byte[][] pictures;       // null: nothing to send
    byte[][] onDeck = new byte[6][];   // what each key was last sent; only used while holding "sending"

    public DeckWriter(Deck deck)
    {
        this.deck = deck;
        new Thread(Loop) { IsBackground = true, Name = "Deck writer" }.Start();
    }

    /// <summary>For a deck that was just plugged in or woke up: wakes and clears it. Older requests are dropped.</summary>
    public void Start(int percent)
    {
        lock (pending) { start = true; brightness = percent; pictures = null; }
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

    /// <summary>Drops what is waiting, lets the picture being sent finish, then blanks the deck and lets go of it.</summary>
    public void ShutdownDeck()
    {
        lock (pending) { start = keepAlive = false; brightness = -1; pictures = null; }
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
            bool doStart, doKeepAlive;
            int level;
            byte[][] six;
            lock (pending)
            {
                (doStart, doKeepAlive, level, six) = (start, keepAlive, brightness, pictures);
                start = keepAlive = false;
                brightness = -1;
                pictures = null;
            }
            if (!doStart && !doKeepAlive && level < 0 && six == null) return false;

            if (doStart)
            {
                onDeck = new byte[6][];
                deck.Wake();
            }
            if (level >= 0) deck.SetBrightness(level);
            if (doStart) deck.ClearAll();
            if (six != null) SendPictures(six);
            if (doKeepAlive) deck.KeepAlive();
            return true;
        }
    }

    void SendPictures(byte[][] six)
    {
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
}
