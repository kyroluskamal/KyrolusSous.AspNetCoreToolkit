namespace KyrolusSous.Validation.DataAnnotations.UnitTests;

public class DataAnnotationsRequestValidatorTests
{
    [Fact(DisplayName = "ValidateAsync should return ValidationFailures when request is null")]
    public async Task ValidateAsync_ReturnsValidationFailures_WhenRequestIsNull()
    {
        IReadOnlyList<KyrolusValidationFailure> result = await ValidationDataAnnotationTestsHelper.ValidateAsync(null!, KyrolusValidationContext.Default);
        result.ShouldNotBeNull();
        result[0].PropertyName.ShouldBe(string.Empty);
        result[0].ErrorMessage.ShouldBe("Request is required.");
    }

    [Fact(DisplayName = "ValidateAsync should return ValidationFailures when request is invalid")]
    public async Task ValidateAsync_ReturnsValidationFailures_WhenRequestIsInvalid()
    {
        var request = new TestUserRequest(null!, 17, "invalid-email");

        IReadOnlyList<KyrolusValidationFailure> result = await ValidationDataAnnotationTestsHelper.ValidateAsync(request, KyrolusValidationContext.Default);
        result.ShouldNotBeNull();
        result.Count.ShouldBe(3);

        var nameFailure = result.FirstOrDefault(f => f.PropertyName == nameof(TestUserRequest.Name));
        nameFailure.ShouldNotBeNull();
        nameFailure.ErrorMessage.ShouldBe("Name is required.");

        var ageFailure = result.FirstOrDefault(f => f.PropertyName == nameof(TestUserRequest.Age));
        ageFailure.ShouldNotBeNull();
        ageFailure.ErrorMessage.ShouldBe("Age must be between 18 and 120.");

        var emailFailure = result.FirstOrDefault(f => f.PropertyName == nameof(TestUserRequest.Email));
        emailFailure.ShouldNotBeNull();
        emailFailure.ErrorMessage.ShouldBe("Invalid email format.");

        var addressFailure = result.FirstOrDefault(f => f.PropertyName == nameof(TestUserRequest.Address));
        addressFailure.ShouldBeNull();
        addressFailure?.ErrorMessage.ShouldBe("Validation error.");
    }

    [Fact(DisplayName = "ValidateAsync should return empty list when request is valid")]
    public async Task ValidateAsync_ReturnsEmptyList_WhenRequestIsValid()
    {
        var request = new TestUserRequest("John Doe", 25, "john.doe@example.com", "123 Main St");

        IReadOnlyList<KyrolusValidationFailure> result = await ValidationDataAnnotationTestsHelper.ValidateAsync(request, KyrolusValidationContext.Default);
        result.ShouldNotBeNull();
        result.Count.ShouldBe(0);
    }

    [Fact(DisplayName = "ValidateAsync handles object-level validation failures without member names and fallback error messages")]
    public async Task ValidateAsync_HandlesObjectLevelAndNullErrorMessageFailures()
    {
        var validator = new DataAnnotationsRequestValidator<ValidatableRequestWithNoMembers>();
        var request = new ValidatableRequestWithNoMembers();

        IReadOnlyList<KyrolusValidationFailure> result = await validator.ValidateAsync(request, KyrolusValidationContext.Default);
        result.ShouldNotBeNull();
        result.Count.ShouldBe(2);

        result[0].PropertyName.ShouldBe(string.Empty);
        result[0].ErrorMessage.ShouldBe("Object level validation failed.");

        result[1].PropertyName.ShouldBe(string.Empty);
        result[1].ErrorMessage.ShouldBe("Validation error.");
    }

    [Fact(DisplayName = "ValidateAsync passes KyrolusValidationContext into ValidationContext.Items dictionary")]
    public async Task ValidateAsync_PassesKyrolusValidationContext_ToValidationItems()
    {
        var validator = new DataAnnotationsRequestValidator<ContextCapturingRequest>();
        var request = new ContextCapturingRequest();
        var customContext = KyrolusValidationContext.Default;

        IReadOnlyList<KyrolusValidationFailure> result = await validator.ValidateAsync(request, customContext);
        result.ShouldNotBeNull();
        result.Count.ShouldBe(0);
    }

    [Fact(DisplayName = "ValidateAsync with cancelled CancellationToken throws OperationCanceledException")]
    public async Task ValidateAsync_WithCancelledToken_ThrowsOperationCanceledException()
    {
        var validator = new DataAnnotationsRequestValidator<TestUserRequest>();
        var request = new TestUserRequest("John Doe", 25, "john.doe@example.com");

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await validator.ValidateAsync(request, KyrolusValidationContext.Default, cts.Token);
        });
    }

    [Fact(DisplayName = "ValidateAsync tags failures with RuleSet/Groups from [KyrolusValidationScope] when the requested scope matches")]
    public async Task ValidateAsync_TagsFailure_WhenScopeMatchesContext()
    {
        var validator = new DataAnnotationsRequestValidator<ScopedTestRequest>();
        var request = new ScopedTestRequest();

        var result = await validator.ValidateAsync(request, new KyrolusValidationContext(RuleSets: ["Create"]));

        var passwordFailure = result.ShouldHaveSingleItem();
        passwordFailure.PropertyName.ShouldBe(nameof(ScopedTestRequest.Password));
        passwordFailure.RuleSet.ShouldBe("Create");
    }

    [Fact(DisplayName = "ValidateAsync drops a failure whose [KyrolusValidationScope] RuleSet doesn't match the requested context")]
    public async Task ValidateAsync_DropsFailure_WhenScopeDoesNotMatchContext()
    {
        var validator = new DataAnnotationsRequestValidator<ScopedTestRequest>();
        var request = new ScopedTestRequest { Password = "already-set" };

        var result = await validator.ValidateAsync(request, new KyrolusValidationContext(RuleSets: ["Update"]));

        result.ShouldNotContain(f => f.PropertyName == nameof(ScopedTestRequest.Password));
        result.ShouldNotContain(f => f.PropertyName == nameof(ScopedTestRequest.Name));
    }

    [Fact(DisplayName = "ValidateAsync tags a failure with its declared Groups regardless of RuleSet filtering")]
    public async Task ValidateAsync_TagsFailure_WithDeclaredGroups()
    {
        var validator = new DataAnnotationsRequestValidator<ScopedTestRequest>();
        var request = new ScopedTestRequest { Password = "already-set", Name = "already-set" };

        var result = await validator.ValidateAsync(request, KyrolusValidationContext.Default);

        var createdByFailure = result.ShouldHaveSingleItem();
        createdByFailure.PropertyName.ShouldBe(nameof(ScopedTestRequest.CreatedBy));
        createdByFailure.Groups.ShouldNotBeNull();
        createdByFailure.Groups.ShouldContain("Audit");
    }

    [Fact(DisplayName = "ValidateAsync with null KyrolusValidationContext uses default context")]
    public async Task ValidateAsync_WithNullContext_UsesDefaultContext()
    {
        var validator = new DataAnnotationsRequestValidator<ContextCapturingRequest>();
        var request = new ContextCapturingRequest();

        IReadOnlyList<KyrolusValidationFailure> result = await validator.ValidateAsync(request);
        result.ShouldNotBeNull();
        result.Count.ShouldBe(0);
    }

    [Fact(DisplayName = "ValidateAsync executes .NET 11 AsyncValidationAttribute and returns failure")]
    public async Task ValidateAsync_ExecutesAsyncValidationAttribute()
    {
        var validator = new DataAnnotationsRequestValidator<AsyncAttributeRequest>();
        var request = new AsyncAttributeRequest { Code = "TAKEN" };

        var result = await validator.ValidateAsync(request);

        var failure = result.ShouldHaveSingleItem();
        failure.PropertyName.ShouldBe(nameof(AsyncAttributeRequest.Code));
        failure.ErrorMessage.ShouldBe("Code is already taken.");
    }

    [Fact(DisplayName = "ValidateAsync executes .NET 11 IAsyncValidatableObject and returns failures")]
    public async Task ValidateAsync_ExecutesIAsyncValidatableObject()
    {
        var validator = new DataAnnotationsRequestValidator<AsyncValidatableRequest>();
        var request = new AsyncValidatableRequest { Start = 10, End = 5 };

        var result = await validator.ValidateAsync(request);

        var failure = result.ShouldHaveSingleItem();
        failure.PropertyName.ShouldBe(nameof(AsyncValidatableRequest.End));
        failure.ErrorMessage.ShouldBe("End must be greater than Start.");
    }

    private sealed class AsyncUniqueCodeAttribute : AsyncValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
            => throw new InvalidOperationException("Use IsValidAsync.");

        protected override async Task<ValidationResult?> IsValidAsync(
            object? value,
            ValidationContext validationContext,
            CancellationToken cancellationToken)
        {
            await Task.Yield();
            return value is "TAKEN"
                ? new ValidationResult("Code is already taken.", [validationContext.MemberName!])
                : ValidationResult.Success;
        }
    }

    private sealed class AsyncAttributeRequest
    {
        [AsyncUniqueCode]
        public string Code { get; set; } = string.Empty;
    }

    private sealed class AsyncValidatableRequest : IAsyncValidatableObject
    {
        public int Start { get; set; }
        public int End { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
            => throw new InvalidOperationException("Use ValidateAsync.");

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(
            ValidationContext validationContext,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (End <= Start)
            {
                yield return new ValidationResult("End must be greater than Start.", [nameof(End)]);
            }
        }
    }
}
