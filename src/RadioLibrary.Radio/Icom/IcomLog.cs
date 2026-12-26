namespace RadioLibrary.Radio;

// The packets of the control stream have the password and the session token in them, so they are never written, only what
// they are. The CI-V commands and replies are.
internal class IcomLog(Action<string>? write)
{
    public void Info(string message) => write?.Invoke(message);

    public void Civ(string direction, byte[] frame)
    {
        if (write != null) Info($"CI-V {direction} {BitConverter.ToString(frame).Replace('-', ' ')}");
    }
}
