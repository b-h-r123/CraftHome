using CraftHome.Web.Services;

namespace CraftHome.Tests;

public sealed class PlayerAddressTests
{
    [Theory]
    [InlineData("::1")]
    [InlineData("[::1]")]
    public void WizardFormatsIPv6HostOnce(string host)
        => Assert.Equal("[::1]:25565", ServerProvisioner.Address(host, 25565));

    [Theory]
    [InlineData("localhost:25566", AddressScope.Local)]
    [InlineData("LOCALHOST.", AddressScope.Local)]
    [InlineData("test.localhost", AddressScope.Local)]
    [InlineData("127.10.2.3", AddressScope.Local)]
    [InlineData("0.0.0.0:25565", AddressScope.Local)]
    [InlineData("[::]:25565", AddressScope.Local)]
    [InlineData("[::1]:25565", AddressScope.Local)]
    [InlineData("[::ffff:127.0.0.1]:25565", AddressScope.Local)]
    [InlineData("192.168.1.10:25565", AddressScope.Lan)]
    [InlineData("172.16.0.12", AddressScope.Lan)]
    [InlineData("10.0.0.1", AddressScope.Lan)]
    [InlineData("[fd01::42]:25565", AddressScope.Lan)]
    [InlineData("minecraft.local", AddressScope.Lan)]
    [InlineData("play.example.com", AddressScope.Public)]
    [InlineData("play.example.com:25565", AddressScope.Public)]
    [InlineData("", AddressScope.Unknown)]
    [InlineData("play.example.com:0", AddressScope.Unknown)]
    [InlineData("play.example.com:99999", AddressScope.Unknown)]
    [InlineData("play.example.com:", AddressScope.Unknown)]
    [InlineData("user@play.example.com", AddressScope.Unknown)]
    [InlineData("http://example.com:5080", AddressScope.Unknown)]
    [InlineData("play.example.com/path", AddressScope.Unknown)]
    public void InvitationScopeSeparatesLocalAddressesFromPlayerAddresses(string value, AddressScope expected)
        => Assert.Equal(expected, PlayerAddress.Classify(value));
}
