using System;
using System.IO;
using System.Threading.Tasks;

namespace DecayForDummies;

/// <summary>Appends lines to a file per day, without making the HUD wait for the disk.</summary>
public class UseLog(string folder)
{
    private Task _writing = Task.CompletedTask;

    /// <summary>Why the last line could not be written, null = all fine.</summary>
    public volatile string Error;

    public void Write(string line)
    {
        var file = Path.Combine(folder, $"uses_{DateTime.Now:yyyy-MM-dd}.jsonl");
        _writing = _writing.ContinueWith(_ =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(file, line + "\n");
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Error = e.Message;
            }
        }, TaskScheduler.Default);
    }

    public void Flush() => _writing.Wait(1000);
}
