using System.Net;

namespace Pennywise.Model.Tests;

public sealed class PrivateAddressTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.255.255.255", true)]
    [InlineData("126.255.255.255", false)]
    [InlineData("128.0.0.0", false)]
    [InlineData("10.0.0.0", true)]
    [InlineData("10.255.255.255", true)]
    [InlineData("9.255.255.255", false)]
    [InlineData("11.0.0.0", false)]
    [InlineData("172.16.0.0", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.15.255.255", false)]
    [InlineData("172.32.0.0", false)]
    [InlineData("192.168.0.0", true)]
    [InlineData("192.168.255.255", true)]
    [InlineData("192.167.255.255", false)]
    [InlineData("192.169.0.0", false)]
    [InlineData("100.64.0.0", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.0", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("::", false)]
    [InlineData("::2", false)]
    [InlineData("fc00::", true)]
    [InlineData("fdff:ffff::1", true)]
    [InlineData("fbff:ffff::1", false)]
    [InlineData("fe00::", false)]
    [InlineData("fe80::1", true)]
    [InlineData("febf:ffff::1", true)]
    [InlineData("fe7f:ffff::1", false)]
    [InlineData("fec0::", false)]
    [InlineData("2001:4860:4860::8888", false)]
    [InlineData("::ffff:192.168.1.10", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    public void Only_addresses_of_the_house_are_private(string address, bool expected) =>
        Assert.Equal(expected, PrivateAddress.IsPrivate(IPAddress.Parse(address)));
}
