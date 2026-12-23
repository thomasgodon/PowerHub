using System.Buffers.Binary;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Application.Board;
using PowerHub.Domain;
using PowerHub.Tests.Fakes;

namespace PowerHub.Tests;

/// <summary>
/// The whole hub as it starts in a container (<see cref="PowerHubHost"/>, real configuration
/// binding, real polling, the real Modbus library, the real driver) against a fake Modbus TCP
/// server on the loopback interface. One path through everything, on a real clock; the details
/// are tested where they live.
/// </summary>
public class HubEndToEndTests
{
    [Fact]
    public async Task A_configured_meter_is_read_from_a_gateway_and_appears_on_the_board()
    {
        await using var gateway = new FakeModbusServer { Handler = Answer };

        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PowerHubOptions:Lines:0:Name"] = "line1",
            ["PowerHubOptions:Lines:0:Host"] = "127.0.0.1",
            ["PowerHubOptions:Lines:0:Port"] = gateway.Port.ToString(),
            ["PowerHubOptions:Lines:0:PollInterval"] = "00:00:00.100",
            ["PowerHubOptions:Lines:0:Devices:0:Key"] = "meter1",
            ["PowerHubOptions:Lines:0:Devices:0:Name"] = "Meter 1",
            ["PowerHubOptions:Lines:0:Devices:0:Type"] = "SDM120M",
            ["PowerHubOptions:Lines:0:Devices:0:UnitId"] = "5",
            ["PowerHubOptions:Lines:0:Devices:1:Key"] = "meter2",
            ["PowerHubOptions:Lines:0:Devices:1:Type"] = "SDM120M",
            ["PowerHubOptions:Lines:0:Devices:1:UnitId"] = "6",
        });

        await using var app = PowerHubHost.Build(builder);
        var board = app.Services.GetRequiredService<IMeterBoard>();

        // On the board before anything was read.
        Assert.Equal(["meter1", "meter2"], board.Meters.Select(meter => meter.Meter.Key.Value));
        Assert.All(board.Meters, meter => Assert.False(meter.Available));

        await app.StartAsync();
        try
        {
            await Eventually.Holds(() => board.Meters.All(meter => meter.Reading is not null));

            var first = board.Meters[0];
            Assert.True(first.Available);
            Assert.Equal("Meter 1", first.Meter.Name);
            Assert.Equal("Eastron", first.Meter.Manufacturer);
            Assert.Equal(230.2, first.Reading![MeterQuantity.Voltage]!.Value, precision: 4);
            Assert.Equal(1250d, first.Reading[MeterQuantity.ImportReactiveEnergy]); // 1.25 kvarh on the meter
            Assert.Equal(21, first.Reading.Quantities.Count);

            // Each meter got its own answer.
            Assert.Equal(5d, first.Reading[MeterQuantity.Current]);
            Assert.Equal(6d, board.Meters[1].Reading![MeterQuantity.Current]);

            // And said who it is.
            Assert.Equal((0x3000 + 5).ToString(), first.Identity.SerialNumber);
            Assert.Equal("0020", first.Identity.ModelCode);
            Assert.Equal("010A", first.Identity.FirmwareVersion);
            Assert.Equal((0x3000 + 6).ToString(), board.Meters[1].Identity.SerialNumber);

            Assert.True(board.Lines[0].Connected);
            Assert.Equal(1, gateway.Connections);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>An SDM120M with a few known values; every other register is zero.</summary>
    private static ModbusReply Answer(ModbusRequest request)
    {
        var data = new byte[request.Count * 2];

        void Put(int address, float value)
        {
            if (address >= request.Start && address + 2 <= request.Start + request.Count)
            {
                BinaryPrimitives.WriteSingleBigEndian(data.AsSpan((address - request.Start) * 2, 4), value);
            }
        }

        if (request.Function == 4)
        {
            Put(0x0000, 230.2f);
            Put(0x0006, request.UnitId); // the current tells the meters apart
            Put(0x004C, 1.25f);
            return new ModbusReply.Registers(data);
        }

        // The identification, in holding registers.
        return request.Start switch
        {
            0xFC00 => new ModbusReply.Registers([0x00, 0x00, 0x30, request.UnitId]), // serial number
            0xFC02 => new ModbusReply.Registers([0x00, 0x20]),                       // meter code
            0xFC03 => new ModbusReply.Registers([0x01, 0x0A]),                       // software version
            _ => new ModbusReply.Exception(2),
        };
    }
}
