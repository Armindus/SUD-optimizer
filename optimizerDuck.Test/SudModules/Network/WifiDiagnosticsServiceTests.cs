using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;

namespace optimizerDuck.Test.SudModules.Network;

public class WifiDiagnosticsServiceTests
{
    [Fact]
    public void ParseNetshInterfaces_EnglishOutput_ExtractsSsidChannelRatesAndSignal()
    {
        const string sample = """
            There is 1 interface on the system:

                Name                   : Wi-Fi
                Description            : TP-Link Wireless USB Adapter
                State                  : connected
                SSID                   : TP-Link_89FF_5G
                Band                   : 5 GHz
                Channel                : 48
                Receive rate (Mbps)    : 433.3
                Transmit rate (Mbps)   : 433.3
                Signal                 : 94%
                Rssi                   : -52
            """;

        var status = WifiDiagnosticsService.ParseNetshInterfaces(sample);

        Assert.True(status.HasWifiAdapter);
        Assert.True(status.IsConnected);
        Assert.Equal("Wi-Fi", status.InterfaceName);
        Assert.Equal("TP-Link Wireless USB Adapter", status.AdapterDescription);
        Assert.Equal("TP-Link_89FF_5G", status.Ssid);
        Assert.Equal("5 GHz", status.Band);
        Assert.Equal(48, status.Channel);
        Assert.Equal(433.3, status.ReceiveMbps);
        Assert.Equal(433.3, status.TransmitMbps);
        Assert.Equal(94, status.SignalPercent);
        Assert.Equal(-52, status.RssiDbm);
        Assert.True(status.IsLikelyUsbAdapter);
    }

    [Fact]
    public void ParseNetshInterfaces_PortugueseOutput_ExtractsSsidChannelRatesAndSignal()
    {
        const string sample = """
            Existe 1 interface no sistema:

                Nome                     : Wi-Fi
                Descrição                : Intel(R) Wi-Fi 6 AX200 160MHz
                Estado                   : ligado
                SSID                     : Casa_5G
                Banda                    : 5 GHz
                Canal                    : 36
                Taxa de receção (Mbps)   : 866,7
                Taxa de transmissão (Mbps): 866,7
                Sinal                    : 88%
                Rssi                     : -58
            """;

        var status = WifiDiagnosticsService.ParseNetshInterfaces(sample);

        Assert.True(status.HasWifiAdapter);
        Assert.True(status.IsConnected);
        Assert.Equal("Casa_5G", status.Ssid);
        Assert.Equal(36, status.Channel);
        Assert.Equal(866.7, status.ReceiveMbps);
        Assert.Equal(88, status.SignalPercent);
        Assert.False(status.IsLikelyUsbAdapter);
    }

    [Fact]
    public void ParseNetshInterfaces_NoWirelessInterface_ReturnsHasWifiFalse()
    {
        var enEmpty = WifiDiagnosticsService.ParseNetshInterfaces(
            "There is no wireless interface on the system."
        );
        var blank = WifiDiagnosticsService.ParseNetshInterfaces(string.Empty);

        Assert.False(enEmpty.HasWifiAdapter);
        Assert.False(enEmpty.IsConnected);
        Assert.False(blank.HasWifiAdapter);
    }

    [Fact]
    public void ParseUsbSuspendActive_HexOneAndHexZero_ParsesCorrectly()
    {
        const string enabledSample = """
              Power Setting GUID: 48e6b7a6-50f5-4782-a5d4-53bb8f07e226  (Definição de suspensão seletiva USB)
                Current AC Power Setting Index: 0x00000001
                Current DC Power Setting Index: 0x00000001
            """;
        const string disabledSample = """
              Power Setting GUID: 48e6b7a6-50f5-4782-a5d4-53bb8f07e226  (USB selective suspend setting)
                Current AC Power Setting Index: 0x00000000
                Current DC Power Setting Index: 0x00000000
            """;

        Assert.True(WifiDiagnosticsService.ParseUsbSuspendActive(enabledSample));
        Assert.False(WifiDiagnosticsService.ParseUsbSuspendActive(disabledSample));
        Assert.Null(WifiDiagnosticsService.ParseUsbSuspendActive("invalid output"));
    }

    [Fact]
    public void ParseUsbSuspendActive_NativePortugueseLabels_ParsesEnabledAndDisabled()
    {
        const string ptBrEnabled = """
              GUID da Configuração de Energia: 48e6b7a6-50f5-4782-a5d4-53bb8f07e226  (Configuração de suspensão seletiva USB)
                Índice de Configuração Possível: 000
                Índice de Configuração Possível: 001
                Índice de Configuração de Energia CA Atual: 0x00000001
                Índice de Configuração de Energia CC Atual: 0x00000001
            """;
        const string ptPtDisabled = """
              GUID da Definição de Energia: 48e6b7a6-50f5-4782-a5d4-53bb8f07e226  (Definição de suspensão seletiva USB)
                Índice da Definição de Energia CA Atual: 0x00000000
                Índice da Definição de Energia CC Atual: 0x00000000
            """;

        Assert.True(WifiDiagnosticsService.ParseUsbSuspendActive(ptBrEnabled));
        Assert.False(WifiDiagnosticsService.ParseUsbSuspendActive(ptPtDisabled));
    }

    [Fact]
    public void ParseNetshInterfaces_CorruptedOemAccentInDescricao_StillExtractsDescriptionAndUsb()
    {
        const string corruptedSample = """
            Existe 1 interface no sistema:

                Nome                   : Wi-Fi
                Descrio              : TP-Link Wireless USB Adapter
                Estado                 : ligado
                SSID                   : TP-Link_89FF_5G
                Canal                  : 48
                Sinal                  : 94%
            """;

        var status = WifiDiagnosticsService.ParseNetshInterfaces(corruptedSample);

        Assert.True(status.HasWifiAdapter);
        Assert.Equal("TP-Link Wireless USB Adapter", status.AdapterDescription);
        Assert.True(status.IsLikelyUsbAdapter);
    }

    [Fact]
    public void ParseNetshInterfaces_DisconnectedBuiltinAndConnectedUsb_ReturnsConnectedUsbAdapter()
    {
        const string multiAdapterSample = """
            There are 2 interfaces on the system:

                Name                   : Wi-Fi
                Description            : Intel(R) Dual Band Wireless-AC
                State                  : disconnected

                Name                   : Wi-Fi 2
                Description            : TP-Link Wireless USB Adapter
                State                  : connected
                SSID                   : TP-Link_89FF_5G
                Band                   : 5 GHz
                Channel                : 48
                Receive rate (Mbps)    : 433.3
                Transmit rate (Mbps)   : 433.3
                Signal                 : 94%
            """;

        var status = WifiDiagnosticsService.ParseNetshInterfaces(multiAdapterSample);

        Assert.True(status.IsConnected);
        Assert.Equal("Wi-Fi 2", status.InterfaceName);
        Assert.Equal("TP-Link_89FF_5G", status.Ssid);
        Assert.True(status.IsLikelyUsbAdapter);
    }

    [Theory]
    [InlineData("0x00000000", WifiPowerSavingMode.MaximumPerformance)]
    [InlineData("0x00000001", WifiPowerSavingMode.LowPowerSaving)]
    [InlineData("0x00000002", WifiPowerSavingMode.MediumPowerSaving)]
    [InlineData("0x00000003", WifiPowerSavingMode.MaximumPowerSaving)]
    public void ParseWifiPowerSavingMode_HexValues0To3_MapsCorrectEnum(
        string hexIndex,
        WifiPowerSavingMode expected
    )
    {
        var sample = $"""
              Power Setting GUID: 12bbebe6-58d6-4636-95bb-3217ef867c1a  (Power Saving Mode)
                Current AC Power Setting Index: {hexIndex}
                Current DC Power Setting Index: {hexIndex}
            """;

        var parsed = WifiDiagnosticsService.ParseWifiPowerSavingMode(sample);

        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid output")]
    [InlineData("Current AC Power Setting Index: 0x00000009")]
    public void ParseWifiPowerSavingMode_UnsupportedOrEmptyOutput_ReturnsNull(string sample)
    {
        Assert.Null(WifiDiagnosticsService.ParseWifiPowerSavingMode(sample));
    }
}
