using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Standard operations for a workflow slot: commands, channel changes, connection state and deletion.</summary>
public static class WorkflowSlotEx
{
    /// <summary>Returns the standard commands a slot helper drives.</summary>
    public static IReadOnlyCollection<IVeloxCommand> GetStandardCommands
        (this ISlotComponent component)
        =>
        [
            component.SendConnectionCommand,
            component.ReceiveConnectionCommand,
            component.DeleteCommand
        ];

    /// <summary>Sets the slot's channel, tearing down the connections the new channel disallows.</summary>
    /// <remarks>
    /// A channel assignment that removes no connection is runtime state and adds no undo entry. When the
    /// new channel disallows existing connections, the channel write and every removed link are submitted
    /// together as one undoable step; undo restores both the previous channel and the removed links.
    /// </remarks>
    public static void StandardSetChannel(this ISlotComponent component, SlotChannel channel)
    {
        if (component.Parent?.Parent is null)
        {
            WorkflowGuard.Fail("The slot is not attached to a tree; SetChannel cannot clean up existing connections.");
            return;
        }
        var from = component.Channel;
        var events = component.GetHelper() as ISlotEvents;
        var handle = events?.RaiseChannelChanging(from, channel) ?? new WorkflowEventHandle();
        if (handle.PreventDefault) return;

        var tree = component.Parent.Parent;
        var linksToRemove = new List<ILinkComponent>();
        var seen = new HashSet<ILinkComponent>(WorkflowReferenceEqualityComparer<ILinkComponent>.Instance);

        bool allowsTargets = channel.HasFlag(SlotChannel.OneTarget)
                             || channel.HasFlag(SlotChannel.OneBoth)
                             || channel.HasFlag(SlotChannel.MultipleTargets)
                             || channel.HasFlag(SlotChannel.MultipleBoth);
        bool allowsSources = channel.HasFlag(SlotChannel.OneSource)
                             || channel.HasFlag(SlotChannel.OneBoth)
                             || channel.HasFlag(SlotChannel.MultipleSources)
                             || channel.HasFlag(SlotChannel.MultipleBoth);

        if (!allowsTargets && tree.LinksMap.TryGetValue(component, out var outgoing))
        {
            foreach (var link in outgoing.Values)
            {
                if (link is not null && seen.Add(link)) linksToRemove.Add(link);
            }
        }

        if (!allowsSources)
        {
            foreach (var senderEntry in tree.LinksMap)
            {
                if (senderEntry.Value.TryGetValue(component, out var link) && link is not null && seen.Add(link))
                {
                    linksToRemove.Add(link);
                }
            }
        }

        if (linksToRemove.Count == 0)
        {
            component.Channel = channel;
            events?.RaiseChannelChanged(from, channel, handle);
            return;
        }

        var removal = linksToRemove.ToArray();
        tree.StandardSubmit(new ActionPair(
            () =>
            {
                component.Channel = channel;
                foreach (var link in removal)
                {
                    WorkflowLinkEx.RemoveLinkFromTree(tree, link);
                }
            },
            () =>
            {
                component.Channel = from;
                for (var i = removal.Length - 1; i >= 0; i--)
                {
                    WorkflowLinkEx.RestoreLinkToTree(tree, removal[i]);
                }
            }));

        events?.RaiseChannelChanged(from, channel, handle);
    }

    /// <summary>Recomputes the slot's connection state from its targets and sources.</summary>
    /// <remarks>The two preview bits are owned by an in-progress drag, not by the connection lists; they survive the recompute.</remarks>
    public static void StandardUpdateState(this ISlotComponent component)
    {
        bool hasOutgoingConnections = component.Targets.Count > 0;
        bool hasIncomingConnections = component.Sources.Count > 0;

        var preview = component.State & (SlotState.PreviewSender | SlotState.PreviewReceiver);
        component.State = preview | ((hasOutgoingConnections, hasIncomingConnections) switch
        {
            (true, false) => SlotState.Sender,
            (false, true) => SlotState.Receiver,
            (true, true) => SlotState.Sender | SlotState.Receiver,
            (false, false) => SlotState.StandBy,
        });
    }

    /// <summary>Starts a connection from the slot through its tree.</summary>
    public static void StandardSendConnection(this ISlotComponent component)
    {
        var tree = component.Parent?.Parent;
        if (tree is null)
        {
            WorkflowGuard.Fail("The slot is not attached to a tree; the connection cannot be sent.");
            return;
        }
        tree.GetHelper()?.SendConnection(component);
    }
    /// <summary>Completes a connection at the slot through its tree.</summary>
    public static void StandardReceiveConnection(this ISlotComponent component)
    {
        var tree = component.Parent?.Parent;
        if (tree is null)
        {
            WorkflowGuard.Fail("The slot is not attached to a tree; the connection cannot be received.");
            return;
        }
        tree.GetHelper().ReceiveConnection(component);
    }

    /// <summary>Deletes the slot and its links as one undoable step.</summary>
    public static void StandardDelete(this ISlotComponent component)
    {
        if (component.Parent is null)
        {
            WorkflowGuard.Fail("The slot is not attached to a node; deletion cannot be performed.");
            return;
        }

        HashSet<ILinkComponent> links = [];

        foreach (var target in component.Targets)
        {
            var targetTree = target.Parent?.Parent;

            if ((targetTree?.LinksMap.TryGetValue(component, out var dic) ?? false) &&
                dic.TryGetValue(target, out var link))
            {
                links.Add(link);
            }
        }

        foreach (var source in component.Sources)
        {
            var sourceTree = source.Parent?.Parent;

            if ((sourceTree?.LinksMap.TryGetValue(source, out var dic) ?? false) &&
                dic.TryGetValue(component, out var link))
            {
                links.Add(link);
            }
        }

        if (component.Parent.Parent is null)
        {
            component.Parent.Slots.Remove(component);
            return;
        }

        var tree = component.Parent.Parent;
        var oldParent = component.Parent;

        tree.GetHelper().Submit(new ActionPair(
            () =>
            {
                foreach (var link in links)
                {
                    WorkflowLinkEx.RemoveLinkFromTree(tree, link);
                }
                component.Parent.Slots.Remove(component);
                component.Parent = null;
            },
            () =>
            {
                oldParent.Slots.Add(component);
                component.Parent = oldParent;
                foreach (var link in links)
                {
                    WorkflowLinkEx.RestoreLinkToTree(tree, link);
                }
            }));
    }

    /// <summary>Whether the slot's channel allows it to send.</summary>
    public static bool StandardCanBeSender(this ISlotComponent component)
        => component.Channel.HasFlag(SlotChannel.OneTarget) ||
           component.Channel.HasFlag(SlotChannel.MultipleTargets) ||
           component.Channel.HasFlag(SlotChannel.OneBoth) ||
           component.Channel.HasFlag(SlotChannel.MultipleBoth);

    /// <summary>Whether the slot's channel allows it to receive.</summary>
    public static bool StandardCanBeReceiver(this ISlotComponent component)
        => component.Channel.HasFlag(SlotChannel.OneSource) ||
           component.Channel.HasFlag(SlotChannel.MultipleSources) ||
           component.Channel.HasFlag(SlotChannel.OneBoth) ||
           component.Channel.HasFlag(SlotChannel.MultipleBoth);
}
