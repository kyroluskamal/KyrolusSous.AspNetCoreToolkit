using KyrolusSous.Mediator.Abstractions.Interfaces;
using KyrolusSous.Mediator.Runtime.Config;
using KyrolusSous.Mediator.Runtime.Implementations;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace KyrolusSous.Mediator.Runtime.UnitTests;

public sealed class MediatorSecurityAuditRegressionTests
{
    private sealed class DualOpenBehavior<TRequest, TResponse> :
        IKyrolusPipelineBehavior<TRequest, TResponse>,
        IKyrolusStreamPipelineBehavior<TRequest, TResponse>
        where TRequest : IKyrolusRequest<TResponse>
    {
        public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
            => next(cancellationToken);

        public IAsyncEnumerable<TResponse> Handle(TRequest request, StreamHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
            => next(cancellationToken);
    }

    private sealed record DummyRequest(string Value) : IKyrolusRequest<string>;

    [Fact(DisplayName = "AddOpenBehavior Registers Both Request And Stream Interfaces For Dual Behaviors")]
    public void AddOpenBehavior_Registers_Both_Request_And_Stream_Interfaces()
    {
        var config = new KyrolusMediatorConfiguration();
        config.AddOpenBehavior(typeof(DualOpenBehavior<,>));

        config.OpenBehaviors.ShouldContain(r =>
            r.Service == typeof(IKyrolusPipelineBehavior<,>)
            && r.Implementation == typeof(DualOpenBehavior<,>));

        config.OpenStreamBehaviors.ShouldContain(r =>
            r.Service == typeof(IKyrolusStreamPipelineBehavior<,>)
            && r.Implementation == typeof(DualOpenBehavior<,>));
    }

    [Fact(DisplayName = "ValidateClosedOpenBehaviorsRegistered Fails Closed When Missing And Passes When Closed")]
    public void ValidateClosedOpenBehaviorsRegistered_Enforces_Closed_Registrations()
    {
        var config = new KyrolusMediatorConfiguration();
        config.AddOpenBehavior(typeof(DualOpenBehavior<,>));

        var missingServices = new ServiceCollection();
        Should.Throw<InvalidOperationException>(() =>
            MediatorExtensions.ValidateClosedOpenBehaviorsRegistered(missingServices, config));

        var closedServices = new ServiceCollection();
        closedServices.AddTransient<IKyrolusPipelineBehavior<DummyRequest, string>, DualOpenBehavior<DummyRequest, string>>();
        closedServices.AddTransient<IKyrolusStreamPipelineBehavior<DummyRequest, string>, DualOpenBehavior<DummyRequest, string>>();

        Should.NotThrow(() =>
            MediatorExtensions.ValidateClosedOpenBehaviorsRegistered(closedServices, config));
    }

    [Fact(DisplayName = "BoundedParallel Strategy Waits For InFlight Tasks Before Disposing Semaphore On Cancel")]
    public async Task BoundedParallel_Strategy_Does_Not_Dispose_Semaphore_Early_On_Cancel()
    {
        var strategy = new KyrolusBoundedParallelNotificationPublishStrategy(1);
        using var cts = new CancellationTokenSource();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFinished = false;

        var handlers = new Func<CancellationToken, Task>[]
        {
            async _ =>
            {
                firstStarted.SetResult();
                await releaseFirst.Task;
                firstFinished = true;
            },
            _ => Task.CompletedTask
        };

        var publishTask = strategy.PublishAsync(handlers, cts.Token);
        await firstStarted.Task;
        await cts.CancelAsync();

        await Task.Delay(50);
        releaseFirst.SetResult();

        await Should.ThrowAsync<OperationCanceledException>(async () => await publishTask);
        firstFinished.ShouldBeTrue();
    }
}
