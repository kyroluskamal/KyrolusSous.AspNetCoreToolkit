using KyrolusSous.Auth.Abstractions;
using KyrolusSous.Auth.Marten;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace KyrolusSous.Auth.Marten.UnitTests;

public class MartenAuthUserStoreTests
{
    [Fact(DisplayName = "Model Conversion To Auth User And Copy From Preserve All Fields")]
    public void ModelConversion_ToAuthUser_And_CopyFrom_PreserveAllFields()
    {
        var authUser = new KyrolusAuthUser
        {
            Id = "user-marten-1",
            UserName = "kyrolus",
            Email = "kyrolus@marten.com",
            EmailConfirmed = true,
            DisplayName = "Kyrolus Sous",
            Roles = ["Admin", "Architect"],
            Claims = new Dictionary<string, string> { ["dept"] = "Engineering" },
            AccessFailedCount = 2,
            LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(10),
            LockoutEnabled = true,
            SecurityStamp = "stamp-123"
        };

        var doc = new KyrolusMartenAuthUser();
        doc.CopyFrom(authUser);

        doc.Id.ShouldBe("user-marten-1");
        doc.UserName.ShouldBe("kyrolus");
        doc.Email.ShouldBe("kyrolus@marten.com");
        doc.Roles.ShouldContain("Admin");
        doc.Claims["dept"].ShouldBe("Engineering");

        var backToAuth = doc.ToAuthUser();
        backToAuth.Id.ShouldBe(authUser.Id);
        backToAuth.UserName.ShouldBe(authUser.UserName);
        backToAuth.Roles.ShouldContain("Architect");
        backToAuth.Claims["dept"].ShouldBe("Engineering");
    }

    [Fact(DisplayName = "Create Async Stores Document And Saves Changes")]
    public async Task CreateAsync_StoresDocumentAndSavesChanges()
    {
        var session = Substitute.For<IDocumentSession>();
        var store = new KyrolusMartenAuthUserStore(session);

        var user = new KyrolusAuthUser
        {
            UserName = "doc-user",
            Email = "doc@example.com"
        };

        var created = await store.CreateAsync(user);

        created.ShouldNotBeNull();
        session.Received(1).Insert(Arg.Any<KyrolusMartenAuthUser>());
        session.Received(1).Insert(Arg.Any<KyrolusMartenUniqueUserName>());
        session.Received(1).Insert(Arg.Any<KyrolusMartenUniqueEmail>());
        await session.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Find By Id Async Calls Session Load")]
    public async Task FindByIdAsync_CallsSessionLoad()
    {
        var session = Substitute.For<IDocumentSession>();
        var doc = new KyrolusMartenAuthUser
        {
            Id = "user-99",
            UserName = "alice",
            Email = "alice@example.com"
        };

        session.LoadAsync<KyrolusMartenAuthUser>("user-99", Arg.Any<CancellationToken>())
            .Returns(doc);

        var store = new KyrolusMartenAuthUserStore(session);
        var found = await store.FindByIdAsync("user-99");

        found.ShouldNotBeNull();
        found.Id.ShouldBe("user-99");
        found.UserName.ShouldBe("alice");
    }

    [Fact(DisplayName = "Record Failed Attempt Async Updates Document And Saves")]
    public async Task RecordFailedAttemptAsync_UpdatesDocumentAndSaves()
    {
        var session = Substitute.For<IDocumentSession>();
        var doc = new KyrolusMartenAuthUser
        {
            Id = "user-lockout",
            AccessFailedCount = 0
        };

        session.LoadAsync<KyrolusMartenAuthUser>("user-lockout", Arg.Any<CancellationToken>())
            .Returns(doc);

        var store = new KyrolusMartenAuthUserStore(session);
        await store.RecordFailedAttemptAsync("user-lockout", 3, DateTimeOffset.UtcNow.AddMinutes(5));

        doc.AccessFailedCount.ShouldBe(3);
        doc.LockoutEnd.ShouldNotBeNull();
        session.Received(1).Store(doc);
        await session.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Di Registration Add Kyrolus Marten Auth Store Registers Interfaces")]
    public void DiRegistration_AddKyrolusMartenAuthStore_RegistersInterfaces()
    {
        var services = new ServiceCollection();
        var session = Substitute.For<IDocumentSession>();
        services.AddScoped(_ => session);
        services.AddKyrolusMartenAuthStore();

        var provider = services.BuildServiceProvider();

        provider.GetService<IKyrolusAuthUserStore>().ShouldNotBeNull();
        provider.GetService<IKyrolusAuthUserLockoutStore>().ShouldNotBeNull();
    }

    [Fact(DisplayName = "Find By Email Async And Find By User Name Async Throw On Whitespace Or Empty")]
    public async Task FindByEmailAsync_And_FindByUserNameAsync_Throw_OnWhitespaceOrEmpty()
    {
        var session = Substitute.For<IDocumentSession>();
        var store = new KyrolusMartenAuthUserStore(session);

        await Should.ThrowAsync<ArgumentException>(async () => await store.FindByEmailAsync("   "));
        await Should.ThrowAsync<ArgumentException>(async () => await store.FindByUserNameAsync("   "));
    }

    [Fact(DisplayName = "Record Failed Attempt Async Clamps Negative Count")]
    public async Task RecordFailedAttemptAsync_ClampsNegativeCount()
    {
        var session = Substitute.For<IDocumentSession>();
        var user = new KyrolusMartenAuthUser { Id = "user-marten", UserName = "marten" };
        session.LoadAsync<KyrolusMartenAuthUser>("user-marten", Arg.Any<CancellationToken>()).Returns(user);

        var store = new KyrolusMartenAuthUserStore(session);
        await store.RecordFailedAttemptAsync("user-marten", -10, null);

        user.AccessFailedCount.ShouldBe(0);
    }

    [Fact(DisplayName = "Create Async Rejects Duplicate Normalized UserName")]
    public async Task CreateAsync_RejectsDuplicateNormalizedUserName()
    {
        var session = Substitute.For<IDocumentSession>();
        session.LoadAsync<KyrolusMartenUniqueUserName>("DOC-USER", Arg.Any<CancellationToken>())
            .Returns(new KyrolusMartenUniqueUserName { Id = "DOC-USER", UserId = "existing-id" });

        var store = new KyrolusMartenAuthUserStore(session);
        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await store.CreateAsync(new KyrolusAuthUser { UserName = "  doc-user  " }));
    }

    [Fact(DisplayName = "Marten Token Blacklist Retains Revocation Across Default ClockSkew")]
    public async Task MartenTokenBlacklist_RetainsRevocationAcrossDefaultClockSkew()
    {
        var session = Substitute.For<IDocumentSession>();
        KyrolusMartenRevokedToken? stored = null;
        session.When(s => s.Store(Arg.Any<KyrolusMartenRevokedToken[]>()))
            .Do(ci => stored = ci.Arg<KyrolusMartenRevokedToken[]>()[0]);
        session.LoadAsync<KyrolusMartenRevokedToken>("skew-jti", Arg.Any<CancellationToken>())
            .Returns(_ => stored);

        var blacklist = new KyrolusMartenTokenBlacklist(session);
        await blacklist.RevokeTokenAsync("skew-jti", DateTimeOffset.UtcNow.AddSeconds(-30));

        (await blacklist.IsTokenRevokedAsync("skew-jti")).ShouldBeTrue();
    }

    [Fact(DisplayName = "Marten Session Store UpdateActivity Does Not Unrevoke Revoked Session")]
    public async Task MartenSessionStore_UpdateActivity_DoesNotUnrevokeRevokedSession()
    {
        var session = Substitute.For<IDocumentSession>();
        var doc = new KyrolusMartenSessionDocument { Id = "s-1", UserId = "u-1", IsRevoked = true };
        session.LoadAsync<KyrolusMartenSessionDocument>("s-1", Arg.Any<CancellationToken>()).Returns(doc);

        var store = new KyrolusMartenSessionStore(session);
        await store.UpdateActivityAsync("s-1", DateTimeOffset.UtcNow, "1.2.3.4");

        session.DidNotReceive().Store(Arg.Any<KyrolusMartenSessionDocument>());
        doc.IsRevoked.ShouldBeTrue();
    }
}
