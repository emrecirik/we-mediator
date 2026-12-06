using Microsoft.Extensions.DependencyInjection;

namespace We.Mediator.Tests;

public sealed class MediatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(Action<WeMediatorOptions>? configure = null, IServiceCollection? services = null)
    {
        services ??= new ServiceCollection();
        services.AddSingleton<Log>();
        services.AddWeMediator(o =>
        {
            o.RegisterServicesFromAssemblyContaining<MediatorTests>();
            configure?.Invoke(o);
        });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    // ---- Send ----

    [Fact]
    public async Task Send_returns_the_handler_response()
    {
        using var sp = Build();
        var response = await sp.GetRequiredService<IMediator>().Send(new Ping("hi"), Ct);
        Assert.Equal("Pong: hi", response);
    }

    [Fact]
    public async Task Sender_and_publisher_are_registered()
    {
        using var sp = Build();
        Assert.Equal("Pong: x", await sp.GetRequiredService<ISender>().Send(new Ping("x"), Ct));
        await sp.GetRequiredService<IPublisher>().Publish(new Note("x"), Ct);
        Assert.Equal(["handler", "first:x", "second:x"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Void_request_through_RequestHandler_base_returns_Unit()
    {
        using var sp = Build();
        var result = await sp.GetRequiredService<IMediator>().Send(new VoidCommand("a"), Ct);
        Assert.Equal(Unit.Value, result);
        Assert.Equal(["void:a"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Void_request_through_IRequestHandler_of_TRequest_returns_Unit()
    {
        using var sp = Build();
        IRequest command = new UnitCommand();
        Assert.Equal(Unit.Value, await sp.GetRequiredService<IMediator>().Send(command, Ct));
        Assert.Equal(["unit"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Send_null_throws_ArgumentNullException()
    {
        using var sp = Build();
        await Assert.ThrowsAsync<ArgumentNullException>(() => sp.GetRequiredService<IMediator>().Send<string>(null!, Ct));
    }

    [Fact]
    public async Task Missing_handler_throws_InvalidOperationException_naming_the_request()
    {
        using var sp = Build();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sp.GetRequiredService<IMediator>().Send(new Orphan(), Ct));
        Assert.Contains(typeof(Orphan).FullName!, ex.Message);
    }

    // ---- Behaviors ----

    [Fact]
    public async Task Behaviors_run_in_registration_order_first_is_outermost()
    {
        using var sp = Build(o => o.AddOpenBehavior(typeof(OuterBehavior<,>)).AddBehavior<Ping, string, PingOnlyBehavior>().AddOpenBehavior(typeof(InnerBehavior<,>)));
        await sp.GetRequiredService<IMediator>().Send(new Ping("x"), Ct);
        Assert.Equal(
            ["outer:before", "closed:before", "inner:before", "handler", "inner:after", "closed:after", "outer:after"],
            sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Behavior_can_short_circuit_the_handler()
    {
        using var sp = Build(o => o.AddOpenBehavior(typeof(OuterBehavior<,>)).AddBehavior<Ping, string, ShortCircuitBehavior>());
        var response = await sp.GetRequiredService<IMediator>().Send(new Ping("x"), Ct);
        Assert.Equal("cached", response);
        Assert.Equal(["outer:before", "outer:after"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Constrained_open_behavior_only_applies_to_matching_requests()
    {
        using var sp = Build(o => o.AddOpenBehavior(typeof(AuditBehavior<,>)));
        var mediator = sp.GetRequiredService<IMediator>();
        Assert.Equal("audited", await mediator.Send(new AuditedPing(), Ct));
        await mediator.Send(new Ping("x"), Ct);
        Assert.Equal(["audit:AuditedPing", "handler"], sp.GetRequiredService<Log>().Entries);
    }

    [Theory]
    [InlineData(typeof(string))]
    [InlineData(typeof(PingOnlyBehavior))]
    [InlineData(typeof(List<>))]
    public void AddOpenBehavior_rejects_types_that_are_not_open_generic_behaviors(Type type)
    {
        Assert.Throws<ArgumentException>(() => new WeMediatorOptions().AddOpenBehavior(type));
    }

    // ---- Cancellation ----

    [Fact]
    public async Task Token_reaches_the_handler_even_when_a_behavior_calls_next_without_it()
    {
        using var sp = Build(o => o.AddOpenBehavior(typeof(InnerBehavior<,>)));
        using var cts = new CancellationTokenSource();
        var received = await sp.GetRequiredService<IMediator>().Send(new TokenProbe(), cts.Token);
        Assert.Equal(cts.Token, received);
    }

    [Fact]
    public async Task Canceled_token_cancels_the_request()
    {
        using var sp = Build(o => o.AddOpenBehavior(typeof(OuterBehavior<,>)));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sp.GetRequiredService<IMediator>().Send(new TokenProbe(), cts.Token));
    }

    // ---- Notifications ----

    [Fact]
    public async Task Publish_reaches_every_handler_of_the_runtime_type()
    {
        using var sp = Build();
        INotification note = new Note("n");
        await sp.GetRequiredService<IMediator>().Publish(note, Ct);
        Assert.Equal(["first:n", "second:n"], sp.GetRequiredService<Log>().Entries);
    }

    [Theory]
    [InlineData(NotificationPublishStrategy.Sequential)]
    [InlineData(NotificationPublishStrategy.SequentialAll)]
    [InlineData(NotificationPublishStrategy.Parallel)]
    public async Task Publish_without_handlers_completes(NotificationPublishStrategy strategy)
    {
        using var sp = Build(o => o.PublishStrategy = strategy);
        await sp.GetRequiredService<IMediator>().Publish(new UnhandledNote(), Ct);
    }

    [Fact]
    public async Task Publish_null_throws_ArgumentNullException()
    {
        using var sp = Build();
        await Assert.ThrowsAsync<ArgumentNullException>(() => sp.GetRequiredService<IMediator>().Publish<Note>(null!, Ct));
    }

    [Fact]
    public async Task Sequential_stops_at_the_first_exception()
    {
        using var sp = Build();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sp.GetRequiredService<IMediator>().Publish(new FailingNote(), Ct));
        Assert.Equal("A failed", ex.Message);
        Assert.Empty(sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task SequentialAll_runs_every_handler_then_throws_AggregateException()
    {
        using var sp = Build(o => o.PublishStrategy = NotificationPublishStrategy.SequentialAll);
        var ex = await Assert.ThrowsAsync<AggregateException>(() => sp.GetRequiredService<IMediator>().Publish(new FailingNote(), Ct));
        Assert.Equal(["A failed", "B failed"], ex.InnerExceptions.Select(e => e.Message));
        Assert.Equal(["recorder"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Parallel_starts_every_handler_and_propagates_a_failure()
    {
        using var sp = Build(o => o.PublishStrategy = NotificationPublishStrategy.Parallel);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sp.GetRequiredService<IMediator>().Publish(new FailingNote(), Ct));
        Assert.Equal(["recorder"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Parallel_runs_handlers_concurrently()
    {
        using var sp = Build(o => o.PublishStrategy = NotificationPublishStrategy.Parallel);
        var note = new Rendezvous();
        await sp.GetRequiredService<IMediator>().Publish(note, Ct);
        Assert.True(note.AllArrived.Task.IsCompletedSuccessfully);
    }

    // ---- Streams ----

    [Fact]
    public async Task CreateStream_yields_the_handler_items()
    {
        using var sp = Build();
        var items = new List<int>();
        await foreach (var i in sp.GetRequiredService<IMediator>().CreateStream(new CountTo(3), Ct))
        {
            items.Add(i);
        }

        Assert.Equal([1, 2, 3], items);
    }

    [Fact]
    public async Task CreateStream_honours_cancellation()
    {
        using var sp = Build();
        using var cts = new CancellationTokenSource();
        var items = new List<int>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var i in sp.GetRequiredService<IMediator>().CreateStream(new CountTo(100), cts.Token))
            {
                items.Add(i);
                if (i == 2)
                {
                    await cts.CancelAsync();
                }
            }
        });
        Assert.Equal([1, 2], items);
    }

    [Fact]
    public void CreateStream_without_handler_throws_InvalidOperationException_naming_the_request()
    {
        using var sp = Build();
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IMediator>().CreateStream(new OrphanStream(), Ct));
        Assert.Contains(typeof(OrphanStream).FullName!, ex.Message);
    }

    [Fact]
    public void CreateStream_null_throws_ArgumentNullException()
    {
        using var sp = Build();
        Assert.Throws<ArgumentNullException>(() => sp.GetRequiredService<IMediator>().CreateStream<int>(null!, Ct));
    }

    // ---- Registration ----

    [Fact]
    public void Scanning_registers_request_notification_and_stream_handlers()
    {
        var services = new ServiceCollection();
        services.AddWeMediator(o => o.RegisterServicesFromAssembly(typeof(MediatorTests).Assembly));
        Assert.Contains(services, d => d.ServiceType == typeof(IRequestHandler<Ping, string>) && d.ImplementationType == typeof(PingHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IRequestHandler<VoidCommand, Unit>) && d.ImplementationType == typeof(VoidCommandHandler));
        Assert.Equal(2, services.Count(d => d.ServiceType == typeof(INotificationHandler<Note>)));
        Assert.Contains(services, d => d.ServiceType == typeof(IStreamRequestHandler<CountTo, int>));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(SecondPingHandler));
        Assert.DoesNotContain(services, d => d.ImplementationType?.IsGenericTypeDefinition == true && d.ServiceType != typeof(IPipelineBehavior<,>));
    }

    [Fact]
    public async Task Open_generic_handlers_are_skipped()
    {
        using var sp = Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => sp.GetRequiredService<IMediator>().Send(new GenericRequest<int>(1), Ct));
    }

    [Fact]
    public void Duplicate_request_handler_throws_at_registration()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRequestHandler<Ping, string>, SecondPingHandler>();
        var ex = Assert.Throws<InvalidOperationException>(() => services.AddWeMediator(o => o.RegisterServicesFromAssemblyContaining<MediatorTests>()));
        Assert.Contains(typeof(Ping).FullName!, ex.Message);
        Assert.Contains(nameof(PingHandler), ex.Message);
        Assert.Contains(nameof(SecondPingHandler), ex.Message);
    }

    [Fact]
    public void Duplicate_factory_registered_handler_throws_at_registration()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRequestHandler<Ping, string>>(_ => new PingHandler(new Log()));
        Assert.Throws<InvalidOperationException>(() => services.AddWeMediator(o => o.RegisterServicesFromAssemblyContaining<MediatorTests>()));
    }

    [Fact]
    public async Task Registering_the_same_assembly_twice_is_harmless()
    {
        var services = new ServiceCollection();
        services.AddWeMediator(o => o.RegisterServicesFromAssemblyContaining<MediatorTests>().RegisterServicesFromAssemblyContaining<Ping>());
        using var sp = Build(services: services);
        await sp.GetRequiredService<IMediator>().Publish(new Note("once"), Ct);
        Assert.Equal(["first:once", "second:once"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public void Null_arguments_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddWeMediator(null!));
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddWeMediator(_ => { }));
        Assert.Throws<ArgumentNullException>(() => new WeMediatorOptions().RegisterServicesFromAssembly(null!));
        Assert.Throws<ArgumentNullException>(() => new WeMediatorOptions().AddOpenBehavior(null!));
    }

    [Fact]
    public void Options_have_documented_defaults()
    {
        var options = new WeMediatorOptions();
        Assert.Equal(NotificationPublishStrategy.Sequential, options.PublishStrategy);
        Assert.Equal(ServiceLifetime.Transient, options.Lifetime);
    }

    // ---- Lifetime ----

    [Fact]
    public async Task Scoped_lifetime_shares_mediator_and_handlers_within_a_scope()
    {
        using var sp = Build(o => o.Lifetime = ServiceLifetime.Scoped);

        Guid first, second, other;
        using (var scope = sp.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<IMediator>());
            Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<ISender>());
            Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<IPublisher>());
            first = await mediator.Send(new InstanceProbe(), Ct);
            second = await mediator.Send(new InstanceProbe(), Ct);
        }

        using (var scope = sp.CreateScope())
        {
            other = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new InstanceProbe(), Ct);
        }

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IMediator>());
    }

    [Fact]
    public async Task Transient_lifetime_creates_new_handlers_per_request()
    {
        using var sp = Build();
        var mediator = sp.GetRequiredService<IMediator>();
        Assert.NotEqual(await mediator.Send(new InstanceProbe(), Ct), await mediator.Send(new InstanceProbe(), Ct));
    }
}
