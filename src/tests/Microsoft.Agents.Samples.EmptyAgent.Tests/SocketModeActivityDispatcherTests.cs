// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EmptyAgent;
using EmptyAgent.SocketMode;
using Microsoft.Agents.Builder;
using Microsoft.Agents.Builder.App;
using Microsoft.Agents.Core.Models;
using Microsoft.Agents.Core.Serialization;
using Microsoft.Agents.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Microsoft.Agents.Samples.EmptyAgent.Tests;

public class SocketModeActivityDispatcherTests
{
    [Fact]
    public async Task MessageActivity_DispatchesThroughMyAgentAndCapturesReply()
    {
        var adapter = new RecordingAdapter();
        await using var provider = BuildServices(adapter, sp =>
            new MyAgent(new AgentApplicationOptions(sp.GetRequiredService<IStorage>())));
        var dispatcher = CreateDispatcher(provider);

        var reply = await dispatcher.DispatchAsync(CreateEnvelope("activity", new Activity
        {
            Type = ActivityTypes.Message,
            Text = "hello",
            ChannelId = Channels.Msteams,
            ServiceUrl = "https://smba.trafficmanager.net/amer/",
            Conversation = new ConversationAccount { Id = "convo1" },
            From = new ChannelAccount { Id = "user1" },
            Recipient = new ChannelAccount { Id = "bot" }
        }), CancellationToken.None);

        Assert.Equal(200, reply.Status);
        Assert.Equal("env-1", reply.EnvelopeId);
        Assert.Null(reply.Body);
        var outbound = Assert.Single(adapter.Sent);
        Assert.Equal("You said: hello", outbound.Text);
    }

    [Fact]
    public async Task InvokeActivity_ReturnsStatusAndBody()
    {
        var adapter = new RecordingAdapter();
        await using var provider = BuildServices(adapter, _ => new InvokeAgent());
        var dispatcher = CreateDispatcher(provider);

        var reply = await dispatcher.DispatchAsync(CreateEnvelope("invoke", new Activity
        {
            Type = ActivityTypes.Invoke,
            Name = "adaptiveCard/action",
            ChannelId = Channels.Msteams,
            ServiceUrl = "https://smba.trafficmanager.net/amer/",
            Conversation = new ConversationAccount { Id = "convo1" },
            From = new ChannelAccount { Id = "user1" },
            Recipient = new ChannelAccount { Id = "bot" }
        }), CancellationToken.None);

        Assert.Equal(200, reply.Status);
        Assert.NotNull(reply.Body);
        var json = JsonSerializer.Serialize(reply.Body);
        Assert.Contains("accepted", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeActivity_TimesOutAfterConfiguredDeadline()
    {
        var adapter = new RecordingAdapter();
        await using var provider = BuildServices(adapter, _ => new HangingInvokeAgent());
        var clock = new ManualSocketModeClock();
        var dispatcher = CreateDispatcher(provider, new SocketModeOptions { InvokeTimeout = TimeSpan.FromSeconds(25) }, clock);

        var dispatch = dispatcher.DispatchAsync(CreateEnvelope("invoke", new Activity
        {
            Type = ActivityTypes.Invoke,
            Name = "adaptiveCard/action",
            ChannelId = Channels.Msteams,
            ServiceUrl = "https://smba.trafficmanager.net/amer/",
            Conversation = new ConversationAccount { Id = "convo1" },
            From = new ChannelAccount { Id = "user1" },
            Recipient = new ChannelAccount { Id = "bot" }
        }), CancellationToken.None);

        await clock.CompleteDelayAsync(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(5));
        var reply = await dispatch.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(500, reply.Status);
        Assert.Null(reply.Body);
    }

    private static SocketModeActivityDispatcher CreateDispatcher(ServiceProvider provider)
    {
        return CreateDispatcher(provider, new SocketModeOptions(), new ManualSocketModeClock());
    }

    private static SocketModeActivityDispatcher CreateDispatcher(ServiceProvider provider, SocketModeOptions options, ManualSocketModeClock clock)
    {
        return new SocketModeActivityDispatcher(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new SocketModeCredentials { ClientId = "client", ClientSecret = "secret", TenantId = "tenant" },
            options,
            clock,
            NullLogger<SocketModeActivityDispatcher>.Instance);
    }

    private static ServiceProvider BuildServices(RecordingAdapter adapter, Func<IServiceProvider, IAgent> agentFactory)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IStorage, MemoryStorage>();
        services.AddSingleton<IChannelAdapter>(adapter);
        services.AddTransient(agentFactory);
        return services.BuildServiceProvider();
    }

    private static SocketActivityEnvelope CreateEnvelope(string type, Activity activity)
    {
        return new SocketActivityEnvelope
        {
            ProtocolVersion = 1,
            Type = type,
            EnvelopeId = "env-1",
            Payload = JsonSerializer.SerializeToElement(activity, ProtocolJsonSerializer.SerializationOptions)
        };
    }

    private sealed class HangingInvokeAgent : IAgent
    {
        public Task OnTurnAsync(ITurnContext turnContext, CancellationToken cancellationToken = default)
        {
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));
            return pending.Task;
        }
    }

    private sealed class InvokeAgent : IAgent
    {
        public Task OnTurnAsync(ITurnContext turnContext, CancellationToken cancellationToken = default)
        {
            return turnContext.SendActivityAsync(new Activity(ActivityTypes.InvokeResponse)
            {
                Value = new InvokeResponse
                {
                    Status = 200,
                    Body = new { status = "accepted" }
                }
            }, cancellationToken);
        }
    }

    private sealed class RecordingAdapter : ChannelAdapter
    {
        public List<IActivity> Sent { get; } = [];

        public override Task<ResourceResponse[]> SendActivitiesAsync(ITurnContext turnContext, IActivity[] activities, CancellationToken cancellationToken)
        {
            var responses = new ResourceResponse[activities.Length];
            for (var i = 0; i < activities.Length; i++)
            {
                var activity = activities[i];
                if (activity.Type == ActivityTypes.InvokeResponse)
                {
                    turnContext.StackState.Set(InvokeResponseKey, activity);
                }
                else
                {
                    Sent.Add(activity);
                }

                responses[i] = new ResourceResponse { Id = Guid.NewGuid().ToString("n") };
            }

            return Task.FromResult(responses);
        }

        public override Task<ResourceResponse> UpdateActivityAsync(ITurnContext turnContext, IActivity activity, CancellationToken cancellationToken)
        {
            return Task.FromResult(new ResourceResponse { Id = activity.Id });
        }

        public override Task DeleteActivityAsync(ITurnContext turnContext, ConversationReference reference, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
