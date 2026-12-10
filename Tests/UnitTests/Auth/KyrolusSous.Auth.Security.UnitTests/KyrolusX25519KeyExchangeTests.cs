using System.Text;
using KyrolusSous.Auth.Security;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace KyrolusSous.Auth.Security.UnitTests;

public sealed class KyrolusX25519KeyExchangeTests
{
    [Fact(DisplayName = "KyrolusX25519KeyExchangeService: Two peers derive identical X25519 shared secrets and HKDF keys")]
    public void TwoPeers_DeriveIdenticalSharedSecretsAndSymmetricKeys()
    {
        var service = new KyrolusX25519KeyExchangeService();
        using var alice = service.GenerateKeyPair();
        using var bob = service.GenerateKeyPair();

        alice.PublicKey.Length.ShouldBe(32);
        bob.PublicKey.Length.ShouldBe(32);

        var aliceSecret = service.DeriveRawSharedSecret(alice.PrivateKey, bob.PublicKey);
        var bobSecret = service.DeriveRawSharedSecret(bob.PrivateKey, alice.PublicKey);

        aliceSecret.ShouldBe(bobSecret);

        var salt = Encoding.UTF8.GetBytes("kyrolus-salt");
        var info = Encoding.UTF8.GetBytes("session-key-v1");
        var aliceKey = service.DeriveSymmetricKey(alice.PrivateKey, bob.PublicKey, 32, salt, info);
        var bobKey = service.DeriveSymmetricKey(bob.PrivateKey, alice.PublicKey, 32, salt, info);

        aliceKey.Length.ShouldBe(32);
        aliceKey.ShouldBe(bobKey);
        aliceKey.ShouldNotBe(aliceSecret);
    }

    [Fact(DisplayName = "AddKyrolusAuthSecurity: Registers IKyrolusKeyExchangeService in DI")]
    public void AddKyrolusAuthSecurity_RegistersKeyExchangeService()
    {
        var services = new ServiceCollection();
        services.AddKyrolusAuthSecurity();

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IKyrolusKeyExchangeService>().ShouldBeOfType<KyrolusX25519KeyExchangeService>();
    }
}
