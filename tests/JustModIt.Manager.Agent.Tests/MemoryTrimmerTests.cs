using JustModIt.Manager.Agent.Ipc;
using JustModIt.Manager.Agent.Tests.TestSupport;
using JustModIt.Manager.Agent.Tray;
using JustModIt.Manager.Protocol.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace JustModIt.Manager.Agent.Tests;

public sealed class MemoryTrimmerTests
{
    private const long Megabyte = 1024 * 1024;

    private static readonly MemoryTrimSchedule Quick = new(TimeSpan.FromMilliseconds(200), Megabyte, TimeSpan.FromMilliseconds(500));

    private static TimeSpan SeveralQuietSpells => (Quick.QuietPeriod + Quick.FollowUp) * 3;

    [Fact]
    public async Task The_memory_goes_back_once_the_agent_is_quiet_after_starting_and_once_more_later()
    {
        var heap = new CountingHeap { AllocatedBytes = 20 * Megabyte };
        await using var agent = Harness(heap, Quick);

        agent.Start();

        await heap.CompactedAsync(2);
        await Task.Delay(SeveralQuietSpells, AgentHarness.Token);
        heap.Compactions.Should().Be(2);
    }

    [Fact]
    public async Task Work_that_allocated_little_since_the_last_collection_is_not_worth_another()
    {
        var heap = new CountingHeap { AllocatedBytes = 20 * Megabyte, AllocatedAfterTheFirst = Megabyte / 2 };
        await using var agent = Harness(heap, Quick);
        agent.Start();
        await heap.CompactedAsync(2);

        heap.AllocatedBytes += Megabyte * 3 / 4;
        agent.Tray.Pick(TrayCommands.CheckNow);
        await Task.Delay(SeveralQuietSpells, AgentHarness.Token);
        heap.Compactions.Should().Be(2);

        heap.AllocatedBytes += Megabyte / 2;
        agent.Tray.Pick(TrayCommands.CheckNow);
        await heap.CompactedAsync(3);
    }

    [Fact]
    public async Task Nothing_goes_back_while_a_window_is_open_and_closing_it_hands_the_memory_back()
    {
        var heap = new CountingHeap { AllocatedBytes = 20 * Megabyte };
        await using var agent = Harness(heap, Quick);
        agent.Start();
        await heap.CompactedAsync(2);
        var window = await agent.ConnectWindowAsync();

        heap.AllocatedBytes += 10 * Megabyte;
        await window.RequestAsync(new CheckNow());
        await Task.Delay(SeveralQuietSpells, AgentHarness.Token);
        heap.Compactions.Should().Be(2);

        await window.Connection.DisposeAsync();
        await heap.CompactedAsync(3);
    }

    [Fact]
    public async Task Work_that_goes_on_holds_the_collection_back()
    {
        var heap = new CountingHeap { AllocatedBytes = 20 * Megabyte };
        var clock = new FakeTimeProvider();
        await using var agent = Harness(heap, Quick with { QuietPeriod = TimeSpan.FromSeconds(1) }, clock);
        agent.Start();
        await Eventually.HoldsAsync(() => agent.Tray.Tooltip is not null);

        await KeepCheckingAsync(agent, clock);

        heap.Compactions.Should().Be(0);
        await heap.CompactedAsync(1, clock);
    }

    [Fact]
    public async Task The_later_collection_waits_for_work_to_calm_down_however_little_it_allocates()
    {
        var heap = new CountingHeap { AllocatedBytes = 20 * Megabyte };
        var clock = new FakeTimeProvider();
        await using var agent = Harness(heap, Quick with { FollowUp = TimeSpan.FromSeconds(1) }, clock);
        agent.Start();
        await heap.CompactedAsync(1, clock);

        await KeepCheckingAsync(agent, clock);

        heap.Compactions.Should().Be(1);
        await heap.CompactedAsync(2, clock);
    }

    // Three seconds of checks, whose clock moves only once the agent told of each, so a busy machine adds no quiet of its own.
    private static async Task KeepCheckingAsync(AgentHarness agent, FakeTimeProvider clock)
    {
        var told = 0;
        (await agent.ServiceAsync<StatePublisher>()).Published += (_, _) => Interlocked.Increment(ref told);
        for (var check = 0; check < 30; check++)
        {
            var before = Volatile.Read(ref told);
            agent.Tray.Pick(TrayCommands.CheckNow);
            await Eventually.HoldsAsync(() => Volatile.Read(ref told) > before, "the agent tells of the check");
            clock.Advance(TimeSpan.FromMilliseconds(100));
        }
    }

    private static AgentHarness Harness(CountingHeap heap, MemoryTrimSchedule schedule, TimeProvider? clock = null) => new()
    {
        Configure = services =>
        {
            services.AddSingleton<IManagedHeap>(heap);
            services.AddSingleton(schedule);
            services.AddSingleton(clock ?? TimeProvider.System);
        },
    };

    private sealed class CountingHeap : IManagedHeap
    {
        private long _allocated;
        private int _compactions;

        public long AllocatedBytes
        {
            get => Interlocked.Read(ref _allocated);
            set => Interlocked.Exchange(ref _allocated, value);
        }

        /// <summary>What the agent allocates between the first compaction and the next.</summary>
        public long AllocatedAfterTheFirst { get; init; }

        public int Compactions => Volatile.Read(ref _compactions);

        public long Compact()
        {
            if (Compactions == 0)
            {
                AllocatedBytes += AllocatedAfterTheFirst;
            }

            Interlocked.Increment(ref _compactions);
            return Megabyte;
        }

        public Task CompactedAsync(int count, FakeTimeProvider? clock = null) =>
            Eventually.HoldsAsync(() => Compactions >= count, nudge: () => clock?.Advance(TimeSpan.FromMilliseconds(50)));
    }
}
