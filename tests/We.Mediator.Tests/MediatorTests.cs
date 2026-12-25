using System.Diagnostics;
using System.Diagnostics.Metrics;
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
        Assert.DoesNotContain(services, d => d.ImplementationType?.IsGenericTypeDefinition == true && d.ServiceType != typeof(IRequestPreProcessor<>));
        Assert.Contains(services, d => d.ServiceType == typeof(IRequestPreProcessor<>) && d.ImplementationType == typeof(TracePreProcessor<>));
        Assert.Contains(services, d => d.ServiceType == typeof(IRequestPostProcessor<TracedPing, string>));
        Assert.Contains(services, d => d.ServiceType == typeof(IRequestExceptionHandler<Explode, string, Exception>));
        Assert.Contains(services, d => d.ServiceType == typeof(IRequestExceptionAction<Explode, Exception>));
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

    // ---- Object overloads ----

    [Fact]
    public async Task Send_object_dispatches_on_the_runtime_type()
    {
        using var sp = Build();
        var sender = sp.GetRequiredService<ISender>();
        Assert.Equal("Pong: x", await sender.Send((object)new Ping("x"), Ct));
        Assert.Equal(Unit.Value, await sender.Send((object)new VoidCommand("v"), Ct));
    }

    [Fact]
    public async Task Send_object_rejects_null_and_non_requests()
    {
        using var sp = Build();
        var sender = sp.GetRequiredService<ISender>();
        await Assert.ThrowsAsync<ArgumentNullException>(() => sender.Send((object)null!, Ct));
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => sender.Send(new object(), Ct));
        Assert.Contains("IRequest<TResponse>", ex.Message);
    }

    [Fact]
    public async Task CreateStream_object_yields_boxed_items()
    {
        using var sp = Build();
        var sender = sp.GetRequiredService<ISender>();
        var items = new List<object?>();
        await foreach (var item in sender.CreateStream((object)new CountTo(2), Ct))
        {
            items.Add(item);
        }

        Assert.Equal([1, 2], items);
        Assert.Throws<ArgumentException>(() => sender.CreateStream(new Ping("x"), Ct));
        Assert.Throws<ArgumentNullException>(() => sender.CreateStream((object)null!, Ct));
    }

    [Fact]
    public async Task Publish_object_reaches_the_runtime_type_handlers()
    {
        using var sp = Build();
        var publisher = sp.GetRequiredService<IPublisher>();
        await publisher.Publish((object)new Note("o"), Ct);
        Assert.Equal(["first:o", "second:o"], sp.GetRequiredService<Log>().Entries);
        await Assert.ThrowsAsync<ArgumentNullException>(() => publisher.Publish((object)null!, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => publisher.Publish(new object(), Ct));
    }

    // ---- Pre/post processors ----

    [Fact]
    public async Task Processors_run_around_the_handler_inside_the_behaviors()
    {
        using var sp = Build(o => o.AddOpenBehavior(typeof(OuterBehavior<,>)));
        var request = new TracedPing();
        Assert.Equal("traced", await sp.GetRequiredService<IMediator>().Send(request, Ct));
        Assert.Equal(["pre", "handler", "post:traced"], request.Trail);
        Assert.Equal(["outer:before", "outer:after"], sp.GetRequiredService<Log>().Entries);
    }

    // ---- Exception handlers and actions ----

    [Fact]
    public async Task Most_specific_exception_handler_recovers_and_skips_actions()
    {
        using var sp = Build();
        Assert.Equal("recovered", await sp.GetRequiredService<IMediator>().Send(new Explode("invalid"), Ct));
        Assert.Equal(["handler:InvalidOperationException"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Base_exception_handler_recovers_when_specific_ones_do_not_apply()
    {
        using var sp = Build();
        Assert.Equal("fallback", await sp.GetRequiredService<IMediator>().Send(new Explode("fallback"), Ct));
        Assert.Equal(["handler:Exception"], sp.GetRequiredService<Log>().Entries);
    }

    [Fact]
    public async Task Unhandled_exception_runs_actions_then_propagates_unchanged()
    {
        using var sp = Build();
        var ex = await Assert.ThrowsAsync<FormatException>(() => sp.GetRequiredService<IMediator>().Send(new Explode("fatal"), Ct));
        Assert.Equal("fatal", ex.Message);
        Assert.Equal(["handler:Exception", "action:FormatException"], sp.GetRequiredService<Log>().Entries);
    }

    // ---- Stream behaviors ----

    [Fact]
    public async Task Stream_behaviors_wrap_the_stream_in_registration_order()
    {
        using var sp = Build(o => o.AddOpenStreamBehavior(typeof(StreamLogBehavior<,>)).AddStreamBehavior<CountTo, int, TimesTenStreamBehavior>());
        var items = new List<int>();
        await foreach (var item in sp.GetRequiredService<IMediator>().CreateStream(new CountTo(2), Ct))
        {
            items.Add(item);
        }

        Assert.Equal([10, 20], items);
        Assert.Equal(["stream:CountTo"], sp.GetRequiredService<Log>().Entries);
    }

    [Theory]
    [InlineData(typeof(OuterBehavior<,>))]
    [InlineData(typeof(TimesTenStreamBehavior))]
    public void AddOpenStreamBehavior_rejects_types_that_are_not_open_generic_stream_behaviors(Type type)
    {
        var ex = Assert.Throws<ArgumentException>(() => new WeMediatorOptions().AddOpenStreamBehavior(type));
        Assert.Contains("IStreamPipelineBehavior<TRequest, TResponse>", ex.Message);
    }

    // ---- Notification publisher ----

    [Fact]
    public async Task Custom_notification_publisher_replaces_the_strategy()
    {
        using var sp = Build(o => o.UseNotificationPublisher<ReversePublisher>());
        await sp.GetRequiredService<IMediator>().Publish(new Note("x"), Ct);
        Assert.Equal(["publisher", "second:x", "first:x"], sp.GetRequiredService<Log>().Entries);
    }

    // ---- Handler validation ----

    [Fact]
    public void ValidateHandlers_lists_every_request_without_a_handler()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddWeMediator(o =>
        {
            o.RegisterServicesFromAssemblyContaining<MediatorTests>();
            o.ValidateHandlers = true;
        }));
        Assert.Contains("2 request type(s)", ex.Message);
        Assert.Contains(typeof(Orphan).FullName!, ex.Message);
        Assert.Contains(typeof(OrphanStream).FullName!, ex.Message);
    }

    [Fact]
    public void ValidateHandlers_accepts_handlers_registered_by_hand_beforehand()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRequestHandler<Orphan, int>>(_ => throw new NotSupportedException());
        services.AddTransient<IStreamRequestHandler<OrphanStream, int>>(_ => throw new NotSupportedException());
        services.AddWeMediator(o =>
        {
            o.RegisterServicesFromAssemblyContaining<MediatorTests>();
            o.ValidateHandlers = true;
        });
        Assert.Contains(services, d => d.ServiceType == typeof(IMediator));
    }

    // ---- Telemetry ----

    [Fact]
    public async Task Send_and_Publish_emit_activities_and_durations()
    {
        var activities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == WeMediatorDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => { lock (activities) { activities.Add(a); } },
        };
        ActivitySource.AddActivityListener(activityListener);

        var measurements = new List<Dictionary<string, object?>>();
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == WeMediatorDiagnostics.MeterName && instrument.Name == WeMediatorDiagnostics.DurationInstrumentName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            var entry = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                entry[tag.Key] = tag.Value;
            }

            lock (measurements) { measurements.Add(entry); }
        });
        meterListener.Start();

        using var sp = Build();
        var mediator = sp.GetRequiredService<IMediator>();
        await mediator.Send(new Ping("t"), Ct);
        await mediator.Publish(new Note("t"), Ct);
        await Assert.ThrowsAsync<FormatException>(() => mediator.Send(new Explode("fatal"), Ct));

        var send = Assert.Single(activities, a => a.DisplayName == "Send Ping");
        Assert.Equal(typeof(Ping).FullName, send.GetTagItem(WeMediatorDiagnostics.RequestTypeTag));
        Assert.Equal(ActivityStatusCode.Unset, send.Status);
        Assert.Single(activities, a => a.DisplayName == "Publish Note");
        var failed = Assert.Single(activities, a => a.DisplayName == "Send Explode");
        Assert.Equal(ActivityStatusCode.Error, failed.Status);
        Assert.Equal(typeof(FormatException).FullName, failed.GetTagItem(WeMediatorDiagnostics.ErrorTypeTag));

        Assert.Contains(measurements, m => (string?)m[WeMediatorDiagnostics.OperationTag] == "send"
            && (string?)m[WeMediatorDiagnostics.RequestTypeTag] == typeof(Ping).FullName
            && !m.ContainsKey(WeMediatorDiagnostics.ErrorTypeTag));
        Assert.Contains(measurements, m => (string?)m[WeMediatorDiagnostics.OperationTag] == "publish");
        Assert.Contains(measurements, m => m.TryGetValue(WeMediatorDiagnostics.ErrorTypeTag, out var error) && (string?)error == typeof(FormatException).FullName);
    }
}
