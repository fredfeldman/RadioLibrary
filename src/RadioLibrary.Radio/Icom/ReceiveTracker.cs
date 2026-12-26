namespace RadioLibrary.Radio;

// Follows the sequence numbers of the packets from the radio, finds the packets that were lost, so that they can be
// requested again, and those that came twice.
internal class ReceiveTracker
{
    // a longer gap is not worth repairing
    public const int MaxMissing = 50;
    public const int MaxRequests = 4;
    private const int DuplicateWindow = 500;

    private readonly object lockObject = new();
    private readonly SortedDictionary<ushort, int> Missing = new();
    private ushort? Last;

    // false if the packet has already been received
    public bool Add(ushort sequence)
    {
        // the packets without a number have 0
        if (sequence == 0) return true;

        lock (lockObject)
        {
            if (Last == null) { Last = sequence; return true; }
            ushort last = Last.Value;

            int ahead = (ushort)(sequence - last);
            if (ahead > 0 && ahead <= MaxMissing)
            {
                for (ushort s = (ushort)(last + 1); s != sequence; s++)
                    if (s != 0) Missing[s] = 0;
                if (Missing.Count > MaxMissing) Missing.Clear();
                Last = sequence;
                return true;
            }

            // late or duplicate
            if ((ushort)(last - sequence) <= DuplicateWindow) return Missing.Remove(sequence);

            // a long dropout, or the radio has started from the beginning
            Missing.Clear();
            Last = sequence;
            return true;
        }
    }

    // the packets to request now
    public ushort[] GetMissing()
    {
        lock (lockObject)
        {
            foreach (ushort s in Missing.Where(m => m.Value >= MaxRequests).Select(m => m.Key).ToArray()) Missing.Remove(s);
            var result = Missing.Keys.ToArray();
            foreach (ushort s in result) Missing[s]++;
            return result;
        }
    }
}

// Puts the audio packets in the right order when a lost packet is received again. The later packets wait for it,
// but not for too long. Not thread-safe.
internal class AudioReorderer
{
    // about 100 ms
    public const int MaxHeld = 10;

    private readonly Dictionary<ushort, byte[]?> Held = new();
    private ushort? Next;

    // audio is null in the packets that have a number but no audio. Returns the audio that is ready to play
    public List<byte[]> Add(ushort sequence, byte[]? audio)
    {
        var ready = new List<byte[]>();
        if (sequence == 0 && audio == null) return ready;

        Next ??= sequence;
        if (Next == 0 && sequence != 0) Next = 1;

        int ahead = (ushort)(sequence - Next.Value);

        // too late
        if (ahead > 0x7FFF && 0x10000 - ahead <= ReceiveTracker.MaxMissing) return ready;

        // a long dropout, or the radio has started from the beginning
        if (ahead > ReceiveTracker.MaxMissing)
        {
            foreach (ushort s in GetHeld()) Release(s, ready);
            Next = sequence;
        }

        Held[sequence] = audio;
        ReleaseReady(ready);

        while (Held.Count > MaxHeld)
        {
            Next = GetHeld()[0];
            ReleaseReady(ready);
        }

        return ready;
    }

    private void ReleaseReady(List<byte[]> ready)
    {
        while (Held.ContainsKey(Next!.Value))
        {
            Release(Next.Value, ready);
            Next = (ushort)(Next.Value + 1);

            // the radio may skip 0
            if (Next == 0 && !Held.ContainsKey(0) && Held.ContainsKey(1)) Next = 1;
        }
    }

    private void Release(ushort sequence, List<byte[]> ready)
    {
        if (Held.Remove(sequence, out var audio) && audio != null) ready.Add(audio);
    }

    private ushort[] GetHeld() => Held.Keys.OrderBy(s => (ushort)(s - Next!.Value)).ToArray();
}
