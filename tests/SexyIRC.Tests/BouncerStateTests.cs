using SexyIRC.Bouncer.State;

namespace SexyIRC.Tests;

public class BouncerStateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-state-" + Guid.NewGuid().ToString("N"));
    private string Path_ => Path.Combine(_dir, "state.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Load_MissingFile_IsEmpty()
    {
        var s = BouncerState.Load(Path_);
        Assert.Null(s.GetLastDelivered("net", "c"));
        Assert.Equal(["#a"], s.EffectiveChannels("net", ["#a"]));
    }

    [Fact]
    public void SetLastDelivered_NeverMovesBackwards()
    {
        var s = BouncerState.Load(Path_);
        var t = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        s.SetLastDelivered("Net", "Phone", t);
        s.SetLastDelivered("net", "phone", t.AddHours(-1));
        Assert.Equal(t, s.GetLastDelivered("NET", "PHONE"));
        s.SetLastDelivered("net", "phone", t.AddMinutes(1));
        Assert.Equal(t.AddMinutes(1), s.GetLastDelivered("net", "phone"));
    }

    [Fact]
    public void EffectiveChannels_UnionMinusParted()
    {
        var s = BouncerState.Load(Path_);
        s.RecordJoin("net", "#extra");
        s.RecordJoin("net", "#A");   // already configured, different case
        s.RecordPart("net", "#b");
        Assert.Equal(["#a", "#c", "#extra"], s.EffectiveChannels("net", ["#a", "#B", "#c"]));
        Assert.Equal(["#x"], s.EffectiveChannels("other", ["#x"]));
    }

    [Fact]
    public void RecordPart_RemovesJoined()
    {
        var s = BouncerState.Load(Path_);
        s.RecordJoin("net", "#x");
        s.RecordPart("net", "#X");
        Assert.Empty(s.EffectiveChannels("net", []));
    }

    [Fact]
    public void RecordJoin_AfterPart_Rejoins()
    {
        var s = BouncerState.Load(Path_);
        s.RecordPart("net", "#a");
        Assert.Empty(s.EffectiveChannels("net", ["#a"]));
        s.RecordJoin("net", "#A");
        Assert.Equal(["#a"], s.EffectiveChannels("net", ["#a"]));
    }

    [Fact]
    public void SaveLoad_RoundTrips()
    {
        var s = BouncerState.Load(Path_);
        var t = new DateTimeOffset(2026, 5, 6, 7, 8, 9, 123, TimeSpan.Zero);
        s.SetLastDelivered("net", "phone", t);
        s.RecordJoin("net", "#j1");
        s.RecordJoin("net", "#j2");
        s.RecordPart("net", "#p");
        s.Save();
        Assert.False(File.Exists(Path_ + ".tmp"));

        var r = BouncerState.Load(Path_);
        Assert.Equal(t, r.GetLastDelivered("net", "phone"));
        Assert.Equal(["#c", "#j1", "#j2"], r.EffectiveChannels("net", ["#c", "#p"]));
    }

    [Fact]
    public void Save_OverwritesExisting()
    {
        var s = BouncerState.Load(Path_);
        s.RecordJoin("net", "#a");
        s.Save();
        s.RecordJoin("net", "#b");
        s.Save();
        Assert.Equal(["#a", "#b"], BouncerState.Load(Path_).EffectiveChannels("net", []));
    }

    [Fact]
    public void Save_UsesMode600OnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var s = BouncerState.Load(Path_);
        s.RecordJoin("net", "#a");
        s.Save();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path_));
    }

    [Fact]
    public void Load_CorruptFile_StartsEmptyAndKeepsBadFile()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path_, "{ not json");
        var s = BouncerState.Load(Path_);
        Assert.Null(s.GetLastDelivered("net", "c"));
        Assert.True(File.Exists(Path_ + ".corrupt"));
        Assert.Equal("{ not json", File.ReadAllText(Path_ + ".corrupt"));
        s.RecordJoin("net", "#a");
        s.Save();
        Assert.Equal(["#a"], BouncerState.Load(Path_).EffectiveChannels("net", []));
    }

    [Theory]
    [InlineData("""{"Networks":null}""")]
    [InlineData("""{"Networks":{"net":null}}""")]
    [InlineData("""{"Networks":{"net":{"LastDelivered":null,"Joined":null,"Parted":null}}}""")]
    public void Load_NullShapedJson_IsTreatedAsEmpty(string json)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path_, json);

        var s = BouncerState.Load(Path_);

        Assert.Null(s.GetLastDelivered("net", "c"));
        Assert.Equal(["#a"], s.EffectiveChannels("net", ["#a"]));
    }

    [Fact]
    public void Load_NullNetworkEntry_KeepsTheOtherNetworks()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path_, """{"Networks":{"bad":null,"net":{"Joined":["#x"],"Parted":[null,"#b"]}}}""");

        var s = BouncerState.Load(Path_);

        Assert.Equal(["#a", "#x"], s.EffectiveChannels("net", ["#a", "#b"]));
    }
}
