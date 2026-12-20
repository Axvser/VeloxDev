using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

internal sealed class LinkChain(TreeDefaultViewModel tree, INodeComponent[] nodes)
{
    internal ILinkComponent CreateSecond()
    {
        tree.GetHelper().SendConnection(nodes[1].Slots[1]);
        tree.GetHelper().ReceiveConnection(nodes[2].Slots[0]);
        var link = tree.Links[tree.Links.Count - 1];
        link.IsVisible = true;
        return link;
    }
}
