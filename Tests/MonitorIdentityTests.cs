// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using System.Text;
using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class MonitorIdentityTests
{
    private const string Path = @"\\?\DISPLAY#GSM5B7F#5&2a7e3c1f&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    /// <summary>EDID de 128 octets : en-tête valide, numéro sur 32 bits, descripteur texte 0xFF facultatif.</summary>
    private static byte[] Edid(uint number = 0, string? serialText = null, int descriptor = 72)
    {
        var edid = new byte[128];
        edid[0] = 0x00;
        for (int i = 1; i < 7; i++)
            edid[i] = 0xFF;
        edid[7] = 0x00;
        BitConverter.GetBytes(number).CopyTo(edid, 12);
        // Descripteur de nom (0xFC) toujours présent : il ne doit pas être pris pour un numéro de série
        edid[54 + 3] = 0xFC;
        Encoding.ASCII.GetBytes("LG ULTRAGEAR\n").CopyTo(edid, 54 + 5);
        if (serialText is not null)
        {
            edid[descriptor + 3] = 0xFF;
            var text = Encoding.ASCII.GetBytes(serialText + "\n" + new string(' ', 13));
            Array.Copy(text, 0, edid, descriptor + 5, 13);
        }
        return edid;
    }

    private static MonitorInfo Monitor(string device, string? id = null) =>
        new(device, "Screen", 0, 0, 1920, 1080, false) { Id = id ?? device };

    [Fact]
    public void DevicePathGivesModelAndInstance()
    {
        Assert.Equal(("GSM5B7F", "5&2A7E3C1F&0&UID4352"), MonitorIdentity.ParseDevicePath(Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"\\?\DISPLAY")]
    [InlineData(@"\\?\DISPLAY##")]
    public void UnreadablePathsGiveNoIdentity(string? path)
    {
        Assert.Null(MonitorIdentity.ParseDevicePath(path));
        Assert.Null(MonitorIdentity.FromDevicePath(path, "123"));
    }

    [Fact]
    public void SerialMakesTheIdentityIndependentOfThePort()
    {
        const string otherPort = @"\\?\DISPLAY#GSM5B7F#5&2a7e3c1f&0&UID4357#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
        Assert.Equal("GSM5B7F-205NTAB12345", MonitorIdentity.FromDevicePath(Path, " 205NTAB12345 "));
        Assert.Equal(MonitorIdentity.FromDevicePath(Path, "205NTAB12345"), MonitorIdentity.FromDevicePath(otherPort, "205NTAB12345"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void WithoutSerialThePortIdentifiesTheScreen(string? serial)
    {
        Assert.Equal("GSM5B7F@5&2A7E3C1F&0&UID4352", MonitorIdentity.FromDevicePath(Path, serial));
    }

    [Fact]
    public void EdidSerialPrefersTheTextDescriptor()
    {
        Assert.Equal("205NTAB12345", MonitorIdentity.EdidSerial(Edid(number: 16843009, serialText: "205NTAB12345")));
        Assert.Equal("ABC", MonitorIdentity.EdidSerial(Edid(serialText: "ABC", descriptor: 108)));
    }

    [Fact]
    public void EdidSerialFallsBackToTheNumber()
    {
        Assert.Equal("16843009", MonitorIdentity.EdidSerial(Edid(number: 16843009)));
        Assert.Null(MonitorIdentity.EdidSerial(Edid()));
    }

    [Fact]
    public void InvalidEdidHasNoSerial()
    {
        Assert.Null(MonitorIdentity.EdidSerial(null));
        Assert.Null(MonitorIdentity.EdidSerial(new byte[64]));
        var broken = Edid(number: 5);
        broken[3] = 0x12;
        Assert.Null(MonitorIdentity.EdidSerial(broken));
    }

    [Fact]
    public void MonitorWithoutIdentityKeepsItsWindowsName()
    {
        var monitor = new MonitorInfo(@"\\.\DISPLAY1", "Screen", 0, 0, 1920, 1080, true);
        Assert.Equal(@"\\.\DISPLAY1", monitor.Id);
    }

    [Fact]
    public void EntriesMatchByIdentityOrOldWindowsName()
    {
        var monitor = Monitor(@"\\.\DISPLAY2", "GSM5B7F-1");

        Assert.True(MonitorRefs.Matches("gsm5b7f-1", monitor));
        Assert.True(MonitorRefs.Matches(@"\\.\display2", monitor));   // config d'avant les identifiants
        Assert.False(MonitorRefs.Matches(@"\\.\DISPLAY1", monitor));
        Assert.False(MonitorRefs.Matches("GSM5B7F-2", monitor));
    }

    [Fact]
    public void RenumberedScreenIsFoundByItsIdentity()
    {
        // A et B ont échangé leurs noms Windows : l'identifiant l'emporte sur l'ancien nom
        var a = Monitor(@"\\.\DISPLAY2", "A-1");
        var b = Monitor(@"\\.\DISPLAY1", "B-1");
        var monitors = new[] { b, a };

        Assert.Same(a, MonitorRefs.Find("A-1", monitors));
        Assert.Same(b, MonitorRefs.Find(@"\\.\DISPLAY1", monitors));
        Assert.Null(MonitorRefs.Find("C-1", monitors));   // débranché
    }

    [Fact]
    public void UpgradeReplacesOldNamesOfPluggedScreens()
    {
        var monitors = new[] { Monitor(@"\\.\DISPLAY1", "A-1"), Monitor(@"\\.\DISPLAY2", "B-1") };

        var upgraded = MonitorRefs.Upgrade(new[] { @"\\.\DISPLAY2", @"\\.\DISPLAY5", "C-1", "b-1", "", null }, monitors);

        // DISPLAY5 et C-1 : débranchés, gardés tels quels ; B une seule fois
        Assert.Equal(new[] { "B-1", @"\\.\DISPLAY5", "C-1" }, upgraded);
    }

    [Fact]
    public void UpgradeKeepsTheWeightStoredUnderTheIdentity()
    {
        var monitors = new[] { Monitor(@"\\.\DISPLAY1", "A-1"), Monitor(@"\\.\DISPLAY2", "B-1") };
        var weights = new Dictionary<string, int>
        {
            [@"\\.\DISPLAY1"] = 20,   // ancien poids de A
            ["A-1"] = 60,             // poids réglé depuis : il l'emporte
            [@"\\.\DISPLAY2"] = 30,
            [@"\\.\DISPLAY7"] = 40    // écran débranché
        };

        var upgraded = MonitorRefs.Upgrade(weights, monitors);

        Assert.Equal(3, upgraded.Count);
        Assert.Equal(60, upgraded["A-1"]);
        Assert.Equal(30, upgraded["B-1"]);
        Assert.Equal(40, upgraded[@"\\.\DISPLAY7"]);
    }

    [Fact]
    public void WeightFollowsTheScreenAndReplacesTheOldEntry()
    {
        var monitor = Monitor(@"\\.\DISPLAY2", "B-1");
        var legacy = AnalysisSettings.Default.WithWeight(@"\\.\DISPLAY2", 30);

        Assert.Equal(30, legacy.WeightOf(monitor));   // config d'avant : rangé sous le nom Windows

        var changed = legacy.WithWeight(monitor, 50);
        Assert.Equal(50, changed.WeightOf(monitor));
        Assert.Equal(new[] { "B-1" }, changed.MonitorWeights.Keys);

        // Renuméroté : le poids le suit
        Assert.Equal(50, changed.WeightOf(Monitor(@"\\.\DISPLAY1", "B-1")));
        Assert.Equal(AnalysisSettings.MaxWeight, changed.WithWeight(monitor, AnalysisSettings.MaxWeight).WeightOf(monitor));
    }
}
