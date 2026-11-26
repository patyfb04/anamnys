using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using FluentAssertions;

namespace Anamnys.Tests.OwnRoom;

// design/specs/2026-11-21-own-room-call-design.md §3 (coturn in the AppHost). Model inspection only, as
// AppHostBackupModelTests: nothing is built or started.
public class AppHostOwnRoomModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IDistributedApplicationTestingBuilder> AppHostAsync(params string[] args) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.anamnys_aspire_AppHost>(
            // Pinned, so a developer's own turn-external-ip or ForceRelay setting does not change what these tests see.
            ["--Parameters:resend-api-key=", "--Parameters:backup-enabled=false", "--Parameters:turn-external-ip=", "--OwnRoom:ForceRelay=false",
                .. args], Ct);

#pragma warning disable CS0618 // the same inspection helpers AppHostBackupModelTests uses
    private static async Task<Dictionary<string, string>> EnvironmentAsync(IResource resource) =>
        await ((IResourceWithEnvironment)resource).GetEnvironmentVariableValuesAsync(DistributedApplicationOperation.Publish);

    private static async Task<string[]> ArgumentsAsync(IResource resource) =>
        await ((IResourceWithArgs)resource).GetArgumentValuesAsync(DistributedApplicationOperation.Publish);
#pragma warning restore CS0618

    [Fact]
    public async Task DevRun_StartsPinnedCoturnWithTheAuthSecret_AndHandsTheServerItsUrlsAndSecret()
    {
        // Arrange / Act
        await using var appHost = await AppHostAsync();
        var coturn = appHost.Resources.Single(r => r.Name == "coturn");
        var image = coturn.Annotations.OfType<ContainerImageAnnotation>().Single();
        var script = string.Join(" ", await ArgumentsAsync(coturn));
        var coturnEnv = await EnvironmentAsync(coturn);
        var serverEnv = await EnvironmentAsync(appHost.Resources.Single(r => r.Name == "server"));
        var secret = appHost.Resources.OfType<ParameterResource>().Single(p => p.Name == "turn-secret");

        // Assert
        image.Image.Should().Be("coturn/coturn");
        image.Tag.Should().Be("4.7.0");
        script.Should().Contain("--use-auth-secret").And.Contain("--static-auth-secret=\"$TURN_SECRET\"").And.Contain("--no-cli")
            .And.Contain("--fingerprint").And.Contain("--realm=anamnys").And.Contain("--no-multicast-peers")
            .And.Contain("--denied-peer-ip=10.0.0.0-10.255.255.255").And.Contain("--denied-peer-ip=192.168.0.0-192.168.255.255")
            .And.Contain("--listening-port=3478");
        coturnEnv.Keys.Should().Contain(["TURN_SECRET", "TURN_EXTERNAL_IP"]);
        secret.Secret.Should().BeTrue();
        secret.Default.Should().BeNull();
        serverEnv.Keys.Should().Contain("OwnRoom__TurnSecret");
        serverEnv["OwnRoom__TurnUrls__0"].Should().Be("stun:127.0.0.1:3478");
        serverEnv["OwnRoom__TurnUrls__1"].Should().Be("turn:127.0.0.1:3478?transport=udp");
        serverEnv["OwnRoom__TurnUrls__2"].Should().Be("turn:127.0.0.1:3478?transport=tcp");
        serverEnv["OwnRoom__ForceRelay"].Should().Be("false");
    }

    [Fact]
    public async Task Publish_HasNoDevCoturn_AndRequiresTheTurnSecretAndTheTurnsUrl()
    {
        // Arrange
        var output = Path.Combine(Path.GetTempPath(), "anamnys-apphost-publish-" + Guid.NewGuid().ToString("N"));

        // Act
        await using var appHost = await AppHostAsync("--operation", "publish", "--publisher", "manifest", "--output-path", output);
        var parameters = appHost.Resources.OfType<ParameterResource>().ToDictionary(p => p.Name);

        // Assert
        appHost.Resources.Select(r => r.Name).Should().NotContain("coturn");
        parameters["turn-secret"].Secret.Should().BeTrue();
        parameters["turn-public-url"].Default.Should().BeNull();
        (await EnvironmentAsync(appHost.Resources.Single(r => r.Name == "server"))).Keys
            .Should().Contain(["OwnRoom__TurnSecret", "OwnRoom__TurnUrls__0"]);
    }
}
