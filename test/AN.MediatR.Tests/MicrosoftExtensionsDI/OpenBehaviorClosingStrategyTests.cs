using Microsoft.Extensions.DependencyInjection;

namespace AN.MediatR.Extensions.Microsoft.DependencyInjection.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pipeline;
using Shouldly;
using Xunit;

// Open behaviors the container can't close positionally (#1180).
// Ported from the upstream multi-container suite. Only the containers this project references are covered:
// the cases for containers that close open generics by matching the service type (DryIoc, LightInject)
// need the multi-container test project.
public class OpenBehaviorClosingStrategyTests
{
    private static readonly Dictionary<string, Func<IServiceCollection, IServiceProvider>> Containers = new()
    {
        ["Microsoft"] = services => services.BuildServiceProvider(),
        ["Lamar"] = services => new Lamar.Container(services).ServiceProvider,
    };

    public static IEnumerable<object[]> AllContainers => Containers.Keys.Select(name => new object[] { name });

    public class Log
    {
        public List<string> Messages { get; } = new();
    }

    public interface IClosingLogged
    {
        Log Log { get; }
    }

    // Handlers log through the request rather than injecting Log, since other tests
    // scan this assembly and resolve handlers without registering Log
    public class ClosingListPing(Log log) : IRequest<List<Pong>>, IClosingLogged
    {
        public Log Log { get; } = log;
    }

    public class ClosingListPingHandler : IRequestHandler<ClosingListPing, List<Pong>>
    {
        public Task<List<Pong>> Handle(ClosingListPing request, CancellationToken cancellationToken)
        {
            request.Log.Messages.Add("Handler");
            return Task.FromResult(new List<Pong> { new() });
        }
    }

    // Generic request definitions are skipped by assembly scanning, so a closed GenericListPing<Pong>
    // stands in for a request type from an assembly that isn't scanned
    public class GenericListPing<T> : IRequest<List<T>> { }

    public interface IClosingDbContext { }
    public class ClosingDbContext : IClosingDbContext { }
    public interface IClosingTxCommand<TDbContext> : IRequest where TDbContext : IClosingDbContext { }

    public class ClosingTxCommand(Log log) : IClosingTxCommand<ClosingDbContext>
    {
        public Log Log { get; } = log;
    }

    public class ClosingTxCommandHandler : IRequestHandler<ClosingTxCommand>
    {
        public Task Handle(ClosingTxCommand request, CancellationToken cancellationToken)
        {
            request.Log.Messages.Add("Handler");
            return Task.CompletedTask;
        }
    }

    public class NestedListBehavior<TRequest, TItem>(Log log) : IPipelineBehavior<TRequest, List<TItem>>
        where TRequest : IRequest<List<TItem>>
    {
        public async Task<List<TItem>> Handle(TRequest request, RequestHandlerDelegate<List<TItem>> next, CancellationToken cancellationToken)
        {
            log.Messages.Add("Nested behavior");
            return await next();
        }
    }

    public class ContextTxBehavior<TRequest, TResponse, TDbContext>(Log log) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IClosingTxCommand<TDbContext>
        where TDbContext : IClosingDbContext
    {
        public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            log.Messages.Add($"Tx behavior {typeof(TDbContext).Name}");
            return await next();
        }
    }

    // Logs through the request and is constrained to IClosingLogged, so tests that scan this assembly
    // with AutoRegisterRequestProcessors don't get it applied to their own requests
    public class NestedListPostProcessor<TRequest, TItem> : IRequestPostProcessor<TRequest, List<TItem>>
        where TRequest : IClosingLogged, IRequest<List<TItem>>
    {
        public Task Process(TRequest request, List<TItem> response, CancellationToken cancellationToken)
        {
            request.Log.Messages.Add("Nested post-processor");
            return Task.CompletedTask;
        }
    }

    public class GenericTuplePing<TLeft, TRight> : IRequest<Tuple<TLeft, TRight>> { }
    public class GenericVoidPing<T> : IRequest { }

    // Every parameter appears in the service interface, so a container that matches the service type can close these
    // even though their arity differs from IPipelineBehavior<TRequest, TResponse>
    public class TupleBehavior<TRequest, TLeft, TRight>(Log log) : IPipelineBehavior<TRequest, Tuple<TLeft, TRight>>
        where TRequest : IRequest<Tuple<TLeft, TRight>>
    {
        public async Task<Tuple<TLeft, TRight>> Handle(TRequest request, RequestHandlerDelegate<Tuple<TLeft, TRight>> next, CancellationToken cancellationToken)
        {
            log.Messages.Add("Tuple behavior");
            return await next();
        }
    }

    public class UnitBehavior<TRequest>(Log log) : IPipelineBehavior<TRequest, Unit>
        where TRequest : IRequest
    {
        public async Task<Unit> Handle(TRequest request, RequestHandlerDelegate<Unit> next, CancellationToken cancellationToken)
        {
            log.Messages.Add("Unit behavior");
            return await next();
        }
    }

    private static IServiceCollection CreateServices(Type openBehaviorType, OpenBehaviorClosingStrategy? strategy = null) =>
        CreateServices(cfg => cfg.AddOpenBehavior(openBehaviorType), strategy);

    private static IServiceCollection CreateServices(Action<MediatRServiceConfiguration> configure, OpenBehaviorClosingStrategy? strategy = null)
    {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<Log>();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<OpenBehaviorClosingStrategyTests>();
            if (strategy != null) cfg.OpenBehaviorClosingStrategy = strategy.Value;
            configure(cfg);
        });
        return services;
    }

    [Theory]
    [MemberData(nameof(AllContainers))]
    public async Task Should_apply_nested_generic_behavior_once_for_scanned_requests_by_default(string container)
    {
        var provider = Containers[container](CreateServices(typeof(NestedListBehavior<,>)));

        await provider.GetRequiredService<IMediator>().Send(new ClosingListPing(provider.GetRequiredService<Log>()));

        provider.GetRequiredService<Log>().Messages.ShouldBe(new[] { "Nested behavior", "Handler" });
    }

    [Theory]
    [MemberData(nameof(AllContainers))]
    public void Should_not_apply_nested_generic_behavior_to_unscanned_requests_by_default(string container)
    {
        var provider = Containers[container](CreateServices(typeof(NestedListBehavior<,>)));

        provider.GetServices<IPipelineBehavior<GenericListPing<Pong>, List<Pong>>>()
            .OfType<NestedListBehavior<GenericListPing<Pong>, Pong>>()
            .ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(AllContainers))]
    public async Task Should_apply_behavior_with_extra_type_parameter_once_by_default(string container)
    {
        var provider = Containers[container](CreateServices(typeof(ContextTxBehavior<,,>)));

        await provider.GetRequiredService<IMediator>().Send(new ClosingTxCommand(provider.GetRequiredService<Log>()));

        provider.GetRequiredService<Log>().Messages.ShouldBe(new[] { "Tx behavior ClosingDbContext", "Handler" });
    }

    [Fact]
    public void Should_register_only_the_open_generic_when_closing_in_container()
    {
        var services = CreateServices(typeof(NestedListBehavior<,>), OpenBehaviorClosingStrategy.CloseInContainer);

        services.Where(d => d.ImplementationType is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(NestedListBehavior<,>))
            .ShouldHaveSingleItem()
            .ServiceType.ShouldBe(typeof(IPipelineBehavior<,>));
    }

    [Theory]
    [MemberData(nameof(AllContainers))]
    public async Task Should_still_close_behavior_with_extra_type_parameter_for_scanned_requests_when_closing_in_container(string container)
    {
        var provider = Containers[container](CreateServices(typeof(ContextTxBehavior<,,>), OpenBehaviorClosingStrategy.CloseInContainer));

        await provider.GetRequiredService<IMediator>().Send(new ClosingTxCommand(provider.GetRequiredService<Log>()));

        provider.GetRequiredService<Log>().Messages.ShouldBe(new[] { "Tx behavior ClosingDbContext", "Handler" });
    }

    [Theory]
    [InlineData(typeof(TupleBehavior<,,>))]
    [InlineData(typeof(UnitBehavior<>))]
    public void Should_register_only_the_open_generic_when_closing_in_container_with_different_arity(Type openBehaviorType)
    {
        var services = CreateServices(openBehaviorType, OpenBehaviorClosingStrategy.CloseInContainer);

        services.Where(d => d.ImplementationType is { IsGenericType: true } t && t.GetGenericTypeDefinition() == openBehaviorType)
            .ShouldHaveSingleItem()
            .ServiceType.ShouldBe(typeof(IPipelineBehavior<,>));
    }

    [Theory]
    [MemberData(nameof(AllContainers))]
    public async Task Should_apply_auto_registered_nested_generic_processor_once_when_also_added_explicitly(string container)
    {
        var provider = Containers[container](CreateServices(cfg =>
        {
            // Other tests in this assembly declare open processors with dependencies this container doesn't have
            cfg.TypeEvaluator = type => type.DeclaringType == typeof(OpenBehaviorClosingStrategyTests);
            cfg.AutoRegisterRequestProcessors = true;
            cfg.AddOpenRequestPostProcessor(typeof(NestedListPostProcessor<,>));
        }));

        await provider.GetRequiredService<IMediator>().Send(new ClosingListPing(provider.GetRequiredService<Log>()));

        provider.GetRequiredService<Log>().Messages.ShouldBe(new[] { "Handler", "Nested post-processor" });
    }

    // Fork-specific: only the open processors added by assembly scanning are replaced by closed registrations.
    // An open processor the caller registered before AddMediatR stays as it is.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void Should_leave_caller_registered_open_processor_as_it_is(bool autoRegisterRequestProcessors, int expectedClosedRegistrations)
    {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<Log>();
        services.AddTransient(typeof(IRequestPostProcessor<,>), typeof(NestedListPostProcessor<,>));
        var callerRegistration = services.Last();

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<OpenBehaviorClosingStrategyTests>();
            cfg.AutoRegisterRequestProcessors = autoRegisterRequestProcessors;
        });

        services.Where(d => d.ImplementationType == typeof(NestedListPostProcessor<,>))
            .ShouldHaveSingleItem()
            .ShouldBeSameAs(callerRegistration);
        services.Count(d => d.ImplementationType == typeof(NestedListPostProcessor<ClosingListPing, Pong>))
            .ShouldBe(expectedClosedRegistrations);
    }

    // Assembly scanning only picks up open processors with as many type parameters as the service interface.
    // Processors with extra type parameters have to be added with AddOpenRequestPreProcessor / AddOpenRequestPostProcessor.
    [Fact]
    public void Should_not_auto_register_open_processors_with_extra_type_parameters()
    {
        var services = CreateServices(cfg => cfg.AutoRegisterRequestProcessors = true);

        services.Select(d => d.ImplementationType)
            .Where(t => t is { IsGenericType: true })
            .Select(t => t!.GetGenericTypeDefinition())
            .ShouldNotContain(t =>
                t == typeof(OpenGenericConstraintInferenceTests.ContextPreProcessor<,>)
                || t == typeof(OpenGenericConstraintInferenceTests.ContextPostProcessor<,,>));
    }
}
