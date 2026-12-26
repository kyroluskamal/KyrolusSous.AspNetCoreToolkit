using KyrolusSous.Mapping.Abstractions.Attributes;
using KyrolusSous.Mapping.Abstractions.Context;
using KyrolusSous.Mapping.Runtime;
using KyrolusSous.Mapping.Runtime.Configuration;
using KyrolusSous.Mapping.Runtime.Engine;
using KyrolusSous.Mapping.Runtime.Projections;
using Shouldly;
using Xunit;

namespace KyrolusSous.Mapping.UnitTests;

public sealed class MappingSecurityAuditRegressionTests
{
    private sealed class SecretHolder
    {
        public string Name { get; set; } = "alice";

        [KyrolusIgnoreMap]
        public string PasswordHash { get; set; } = "super-secret-hash";
    }

    private sealed class OrderWithIgnoredNested
    {
        public string Id { get; set; } = "ord-1";
        public SecretHolder User { get; set; } = new();
    }

    private sealed class FlattenedOrderDto
    {
        public string Id { get; set; } = string.Empty;
        public string? UserName { get; set; }
        public string? UserPasswordHash { get; set; }
    }

    private sealed record PositionalUserDto(string Name, string? PasswordHash);

    private sealed record PositionalIgnoredParamDto(string Name, [property: KyrolusIgnoreMap] string? Secret);

    private sealed class SourceWithSecret
    {
        public string Name { get; set; } = "bob";
        public string Secret { get; set; } = "top-secret";
        public string ConditionalField { get; set; } = "restricted";
    }

    private sealed class TargetDto
    {
        public string Name { get; set; } = string.Empty;
        public string? Secret { get; set; }
        public string? ConditionalField { get; set; }
    }

    [Fact(DisplayName = "Flattening Skips Ignored Source Properties")]
    public void Flattening_Skips_Ignored_Source_Properties()
    {
        var mapper = new KyrolusObjectMapper();
        var result = mapper.Map<OrderWithIgnoredNested, FlattenedOrderDto>(new OrderWithIgnoredNested());

        result.Id.ShouldBe("ord-1");
        result.UserName.ShouldBe("alice");
        result.UserPasswordHash.ShouldBeNull();
        KyrolusMemberFlatteningResolver.ResolveFlattenedPath(typeof(OrderWithIgnoredNested), "UserPasswordHash").ShouldBeNull();
    }

    [Fact(DisplayName = "Constructor Parameter Mapping Honors IgnoreMap And Fluent Rules")]
    public void Constructor_Parameter_Mapping_Honors_IgnoreMap_And_Fluent_Rules()
    {
        var config = new KyrolusMappingConfiguration();
        var mapper = new KyrolusObjectMapper(config);

        var dto = mapper.Map<SecretHolder, PositionalUserDto>(new SecretHolder());
        dto.Name.ShouldBe("alice");
        dto.PasswordHash.ShouldBeNull();

        var ignoredParamDto = mapper.Map<SourceWithSecret, PositionalIgnoredParamDto>(new SourceWithSecret());
        ignoredParamDto.Name.ShouldBe("bob");
        ignoredParamDto.Secret.ShouldBeNull();

        var fluentConfig = new KyrolusMappingConfiguration();
        fluentConfig.CreateMap<SourceWithSecret, PositionalUserDto>()
            .ForMember(d => d.Name, opt => opt.Condition((_, _) => false));
        var fluentMapper = new KyrolusObjectMapper(fluentConfig);
        var conditionalDto = fluentMapper.Map<SourceWithSecret, PositionalUserDto>(new SourceWithSecret());
        conditionalDto.Name.ShouldBeNull();
    }

    [Fact(DisplayName = "ProjectTo And GetProjection Honor Fluent Ignore And Condition Rules")]
    public void ProjectTo_And_GetProjection_Honor_Fluent_Ignore_And_Condition_Rules()
    {
        var config = new KyrolusMappingConfiguration();
        config.CreateMap<SourceWithSecret, TargetDto>()
            .ForMember(d => d.Secret, opt => opt.Ignore())
            .ForMember(d => d.ConditionalField, opt => opt.Condition((_, _) => false));

        var mapper = new KyrolusObjectMapper(config);
        var items = new[] { new SourceWithSecret() }.AsQueryable();

        var projected = items.ProjectTo<SourceWithSecret, TargetDto>(mapper).Single();
        projected.Name.ShouldBe("bob");
        projected.Secret.ShouldBeNull();
        projected.ConditionalField.ShouldBeNull();

        var expr = mapper.GetProjection<SourceWithSecret, TargetDto>();
        var viaGetProjection = items.Select(expr).Single();
        viaGetProjection.Name.ShouldBe("bob");
        viaGetProjection.Secret.ShouldBeNull();
        viaGetProjection.ConditionalField.ShouldBeNull();
    }

    [Fact(DisplayName = "RegisterMapped Overload Matches Declared Target Type Lookup")]
    public void RegisterMapped_Overload_Matches_Declared_Target_Type_Lookup()
    {
        var context = new KyrolusMappingContext();
        var source = new SourceWithSecret();
        var target = new TargetDto { Name = "mapped" };

        context.RegisterMapped(source, typeof(object), target);

        context.TryGetMapped(source, typeof(object), out var found).ShouldBeTrue();
        found.ShouldBeSameAs(target);
    }

    private sealed class DeepNode
    {
        public string Value { get; set; } = "node";
        public DeepNode? Next { get; set; }
    }

    private sealed class DeepNodeDto
    {
        public string Value { get; set; } = string.Empty;
        public DeepNodeDto? Next { get; set; }
    }

    [Fact(DisplayName = "Engine Enforces Maximum Mapping Depth On Deep Graphs")]
    public void Engine_Enforces_Maximum_Mapping_Depth_On_Deep_Graphs()
    {
        var root = new DeepNode();
        var current = root;
        for (var i = 0; i < 80; i++)
        {
            current.Next = new DeepNode();
            current = current.Next;
        }

        var mapper = new KyrolusObjectMapper();
        Should.Throw<InvalidOperationException>(() => mapper.Map<DeepNode, DeepNodeDto>(root));
    }
}
