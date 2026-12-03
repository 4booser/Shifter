using System.Net;

using Shifter.Application.Features.Push;

using Xunit;

namespace Shifter.Tests;

/// <summary>Where a browser notification may go: an https address, on the port https has anyway, at one of the push services browsers subscribe with. And what counts as an address on the open internet, which is the only kind the sender connects to.</summary>
public class PushEndpointRulesTests
{
    // ==== The address of a subscription ====

    [Theory]
    // Chrome and the browsers built on it, in both shapes it hands out.
    [InlineData("https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ:APA91bHPRgkF3JUikC4ENAHEeMrd41Zxv3hVZjC9KtT8OvPVGJ-hQMRKRrZuJAEcl7B338qju59zJMjw2DELjzEvxwYv7hH5Ynpc1ODQ0aT4U4OFEeco8ohsN5PjL1iC2dNtk2BAokeMCg2ZXKqpc8FXKmhX94kIxQ")]
    [InlineData("https://fcm.googleapis.com/wp/dQw4w9WgXcQ:APA91bHPRgkF3JUikC4ENAHEeMrd41Zxv3hVZjC9KtT8OvPVGJ")]
    [InlineData("https://jmt17.google.com/fcm/send/dQw4w9WgXcQ:APA91bHPRgkF3JUikC4ENAHEeMrd41Zxv3hVZjC9KtT8OvPVGJ")]
    // Firefox.
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/gAAAAABnZ3J5c2FsdC1fLWFuZC1zb21lLW1vcmUtb2YtdGhlLXNhbWU_")]
    // Edge on Windows.
    [InlineData("https://wns2-par02p.notify.windows.com/w/?token=BQYAAADhNlYkN%2fUuSH2TiP%2bZ1xk9w0fVX5Ig4Xl6dJqmKkVbR3nM0d%3d")]
    [InlineData("https://db5p.notify.windows.com/w/?token=AwYAAACdBX%2bVQq5ZlmxZ8bQ")]
    // Safari on a Mac, and a web app on an iPhone's home screen.
    [InlineData("https://web.push.apple.com/QGuVnqsq1dWhT5cPGnjmI7TdVdYKnvQ0xVh8lyoLCZVuCGC0Rc4Ugy-fU9zjq")]
    // The port an https address has anyway, written out.
    [InlineData("https://fcm.googleapis.com:443/fcm/send/dQw4w9WgXcQ")]
    // A name is the same name in any case.
    [InlineData("https://FCM.GoogleAPIs.com/fcm/send/dQw4w9WgXcQ")]
    public void The_address_of_every_supported_push_service_is_allowed(string endpoint)
    {
        Assert.True(PushEndpointRules.IsAllowed(endpoint));
    }

    [Theory]
    // Not https.
    [InlineData("http://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("ws://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("ftp://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    // Another port.
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com:80/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://web.push.apple.com:4430/QGuVnqsq1dWh")]
    // A number where a name belongs.
    [InlineData("https://127.0.0.1/push")]
    [InlineData("https://10.0.0.7/push")]
    [InlineData("https://169.254.169.254/push")]
    [InlineData("https://192.168.1.10/push")]
    [InlineData("https://142.250.74.106/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://[::1]/push")]
    [InlineData("https://[2a00:1450:4001:81d::200a]/fcm/send/dQw4w9WgXcQ")]
    // A name that is not one of the services.
    [InlineData("https://localhost/push")]
    [InlineData("https://example.org/push")]
    [InlineData("https://googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://www.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://notfcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com.example.org/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com./fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://example.org/fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://example.org/?next=https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    // The services that name a machine in front of their domain are not the
    // bare domain, and not a name that merely ends the same way.
    [InlineData("https://push.services.mozilla.com/wpush/v2/gAAAAABn")]
    [InlineData("https://notify.windows.com/w/?token=AwYAAACd")]
    [InlineData("https://push.apple.com/QGuVnqsq1dWh")]
    [InlineData("https://examplepush.apple.com/QGuVnqsq1dWh")]
    [InlineData("https://web.push.apple.com.example.org/QGuVnqsq1dWh")]
    // Somebody named in front of the host.
    [InlineData("https://user:secret@fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com@example.org/fcm/send/dQw4w9WgXcQ")]
    // Not a whole address.
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("/fcm/send/dQw4w9WgXcQ")]
    [InlineData("//fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https:fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com/fcm/send/with a space")]
    [InlineData(" https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ ")]
    [InlineData("https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ\n")]
    [InlineData("\thttps://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com\\@example.org/fcm/send/dQw4w9WgXcQ")]
    // A letter from outside the ones an address is written in. A browser hands
    // its address out already escaped, so this is not something one gave — in
    // the name, where not every such letter can be read as a name at all, or
    // after it, where each would take more than the one byte the bound counts.
    [InlineData("https://\u00e9.push.apple.com/QGuVnqsq1dWh")]
    [InlineData("https://a\u0378b.push.apple.com/QGuVnqsq1dWh")]
    [InlineData("https://\u0301a.push.apple.com/QGuVnqsq1dWh")]
    [InlineData("https://a\uff0fb.push.apple.com/QGuVnqsq1dWh")]
    [InlineData("https://fcm.googleapis.com/fcm/send/\u4e2d\u6587")]
    [InlineData("https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ\u00a0")]
    [InlineData("https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ\u007f")]
    public void Any_other_address_is_refused(string endpoint)
    {
        Assert.False(PushEndpointRules.IsAllowed(endpoint));
    }

    [Fact]
    public void No_address_at_all_is_refused()
    {
        Assert.False(PushEndpointRules.IsAllowed(null));
    }

    [Fact]
    public void An_address_is_no_longer_than_the_column_can_index()
    {
        const string start = "https://fcm.googleapis.com/fcm/send/";

        string longest = start + new string('a', PushEndpointRules.MaxLength - start.Length);

        Assert.Equal(PushEndpointRules.MaxLength, longest.Length);
        Assert.Equal(PushEndpointRules.MaxLength, System.Text.Encoding.UTF8.GetByteCount(longest));
        Assert.True(PushEndpointRules.IsAllowed(longest));
        Assert.False(PushEndpointRules.IsAllowed(longest + "a"));

        // The unique index is why there is a bound at all: Postgres refuses a
        // btree entry past about 2 700 bytes.
        Assert.True(PushEndpointRules.MaxLength < 2700);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ", "fcm.googleapis.com")]
    [InlineData("http://example.org:8080/a/b?c=d", "example.org")]
    [InlineData("not an address", "?")]
    [InlineData(null, "?")]
    public void A_log_line_names_the_host_and_nothing_else(string? endpoint, string host)
    {
        Assert.Equal(host, PushEndpointRules.HostOf(endpoint));
    }

    // ==== An address on the open internet ====

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("142.250.74.106")]
    [InlineData("17.57.146.20")]
    // Either side of each reserved block is ordinary again.
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.0")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.0")]
    [InlineData("126.255.255.255")]
    [InlineData("128.0.0.0")]
    [InlineData("169.253.255.255")]
    [InlineData("169.255.0.0")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.0")]
    [InlineData("223.255.255.255")]
    [InlineData("2a00:1450:4001:81d::200a")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:4860:4860::8888")]
    // The same IPv4 address in its IPv6 clothes.
    [InlineData("::ffff:8.8.8.8")]
    public void An_address_on_the_open_internet_is_public(string address)
    {
        Assert.True(PushEndpointRules.IsPublic(IPAddress.Parse(address)));
    }

    [Theory]
    // This machine.
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("::1")]
    [InlineData("::")]
    // A private network.
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    // The link itself.
    [InlineData("169.254.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    // A provider's shared address space.
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    // Set aside for protocols, documentation, measurement and the future.
    [InlineData("192.0.0.8")]
    [InlineData("192.0.2.1")]
    [InlineData("192.88.99.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("2001:db8::1")]
    [InlineData("2001::1")]
    [InlineData("3fff::1")]
    // Many receivers at once.
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("ff02::1")]
    // An IPv4 address carried inside an IPv6 one is judged as what it carries.
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2002:7f00:1::1")]
    [InlineData("2002:a00:1::1")]
    [InlineData("::127.0.0.1")]
    public void Every_other_address_is_not(string address)
    {
        Assert.False(PushEndpointRules.IsPublic(IPAddress.Parse(address)));
    }
}
