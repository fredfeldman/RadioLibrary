namespace RadioLibrary.Radio;

// Sends one command at a time and finds the reply to it, whatever way the bytes go
internal class CivExchange(Action<byte[]> send, IcomLog log)
{
    private readonly SemaphoreSlim OneCommand = new(1, 1);
    private readonly object lockObject = new();
    private readonly List<byte> Buffer = new();
    private TaskCompletionSource<byte[]>? Reply;
    private byte[] Command = [];
    private bool AnyAddress;

    // The radio may be set to another one. Commands to the default address go to this one
    public byte RadioAddress = CivFrame.Radio;

    // Asks for the model of the radio, which is its default address, and finds the address that it is set to.
    // Returns null if the radio does not reply
    public async Task<byte?> FindRadioAsync(int tries, CancellationToken token)
    {
        for (int i = 0; i < tries; i++)
            try
            {
                // all radios reply to address 0
                AnyAddress = i % 2 == 1;
                var reply = await ExchangeAsync(CivFrame.BuildFor(AnyAddress ? (byte)0 : CivFrame.Radio, CivFrame.Controller, 0x19, 0x00), 500, token).ConfigureAwait(false);
                var data = CivFrame.GetData(reply);
                if (data.Length == 2) return data[1];
            }
            catch (TimeoutException) { }
            finally { AnyAddress = false; }

        return null;
    }

    public async Task<byte[]> ExchangeAsync(byte[] command, int timeout, CancellationToken token)
    {
        await OneCommand.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (command[2] == CivFrame.Radio)
            {
                command = (byte[])command.Clone();
                command[2] = RadioAddress;
            }

            var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (lockObject) { Command = command; Reply = reply; }

            // a late reply must not be taken for the reply to the next command
            try
            {
                log.Civ("sent", command);
                send(command);
                return await reply.Task.WaitAsync(TimeSpan.FromMilliseconds(timeout), token).ConfigureAwait(false);
            }
            finally { lock (lockObject) Reply = null; }
        }
        finally { OneCommand.Release(); }
    }

    public void Receive(ReadOnlySpan<byte> data)
    {
        lock (lockObject)
        {
            foreach (byte b in data) Buffer.Add(b);
            while (CivFrame.Extract(Buffer) is { } frame) ProcessFrame(frame);
        }
    }

    // The radio also sends the changes of its settings that nobody has asked for, and by a serial port our own commands
    // come back. Both are ignored
    private void ProcessFrame(byte[] frame)
    {
        if (Reply == null || frame[2] != CivFrame.Controller) return;

        bool isReply = frame[4] == Command[4] && (Command.Length <= CivFrame.MinSize || frame.Length > CivFrame.MinSize && frame[5] == Command[5]);
        bool isResult = frame[4] == CivFrame.Ok || frame[4] == CivFrame.Rejected;
        if (!isReply && !isResult) return;

        if (AnyAddress && isReply) RadioAddress = frame[3];
        else if (frame[3] != RadioAddress) return;

        log.Civ("received", frame);
        Reply.TrySetResult(frame);
        Reply = null;
    }
}
