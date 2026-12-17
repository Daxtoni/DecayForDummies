using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DecayForDummies;

/// <summary>Keeps the learn data in one JSON file, without making the HUD wait for the disk.</summary>
public class LearnStore(string file)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IgnoreReadOnlyProperties = true,
    };

    private Task _writing = Task.CompletedTask;

    /// <summary>What went wrong last, null = all fine.</summary>
    public volatile string Error;

    public LearnData Load()
    {
        try
        {
            if (File.Exists(file))
                return JsonSerializer.Deserialize<LearnData>(File.ReadAllText(file), Json) ?? new LearnData();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Keep it for a look, the next save would overwrite it.
            var broken = $"{file}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            Error = $"The learned data could not be read, starting from nothing. Old file: {broken} ({e.Message})";
            try { File.Copy(file, broken); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { Error += $" Not copied: {copy.Message}"; }
        }
        return new LearnData();
    }

    public void Save(LearnData data)
    {
        var text = JsonSerializer.Serialize(data, Json); // now, the data changes while the disk is busy
        _writing = _writing.ContinueWith(_ =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file + ".new", text);
                File.Move(file + ".new", file, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Error = $"Can't write the learned data: {e.Message}";
            }
        }, TaskScheduler.Default);
    }

    public void Flush() => _writing.Wait(1000);
}
