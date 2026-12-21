using VeloxDev.AI;
using VeloxDev.AI.Safety;

namespace VeloxDev.Core.Test.AI;

[TestClass]
public class PermissionModelTests
{
    [AgentContext(AgentLanguages.English, "Permission target")]
    [AgentPermission(AgentPermissions.Observe)]
    internal sealed class PermissionTarget
    {
        public int Plain { get; set; } = 1;

        [AgentPermission(AgentPermissions.Modify)]
        public int Writable { get; set; } = 2;

        [AgentPermission(AgentPermissions.None)]
        public int Secret { get; set; } = 3;

        [AgentPermission(AgentPermissions.None)]
        public void HiddenMethod() { }

        public void VisibleMethod() { }
    }

    [AgentContext(AgentLanguages.English, "Hidden type")]
    [AgentPermission(AgentPermissions.None)]
    internal sealed class HiddenPermissionTarget
    {
        public int Value { get; set; }
    }

    [AgentContext(AgentLanguages.English, "Permission enum")]
    internal enum PermissionMode
    {
        Open,

        [AgentPermission(AgentPermissions.None)]
        Secret,
    }

    [TestMethod]
    public void UnmarkedMembersInheritTheTypePermission_AndNoneIsAbsentEvenForAll()
    {
        var target = new PermissionTarget();

        var all = AgentPropertyAccessor.DiscoverProperties(target, permissions: AgentPermissions.All);
        CollectionAssert.AreEquivalent(
            new[] { nameof(PermissionTarget.Plain), nameof(PermissionTarget.Writable) },
            all.Select(static p => p.Name).ToArray());

        var observed = AgentPropertyAccessor.DiscoverProperties(target, permissions: AgentPermissions.Observe);
        Assert.AreEqual(nameof(PermissionTarget.Plain), observed.Single().Name);
    }

    [TestMethod]
    public void ARequiredPermissionGatesReadingAndWritingTheMember()
    {
        var target = new PermissionTarget();

        Assert.AreEqual(2, AgentPropertyAccessor.GetPropertyValue(target, nameof(PermissionTarget.Writable), AgentPermissions.Modify));
        Assert.IsNull(AgentPropertyAccessor.GetPropertyValue(target, nameof(PermissionTarget.Writable), AgentPermissions.Observe));

        var denied = AgentPropertyAccessor.SetPropertyValue(target, nameof(PermissionTarget.Writable), 9, AgentPermissions.Observe);
        Assert.IsFalse(denied.Success);
        Assert.AreEqual(2, target.Writable);

        var allowed = AgentPropertyAccessor.SetPropertyValue(target, nameof(PermissionTarget.Writable), 9, AgentPermissions.Modify);
        Assert.IsTrue(allowed.Success, allowed.Error);
        Assert.AreEqual(9, target.Writable);
    }

    [TestMethod]
    public void ANoneMemberIsAbsentFromEveryReadSurface()
    {
        var target = new PermissionTarget();

        Assert.IsNull(AgentPropertyAccessor.GetPropertyValue(target, nameof(PermissionTarget.Secret), AgentPermissions.All));
        Assert.IsFalse(AgentPropertyAccessor.SetPropertyValue(target, nameof(PermissionTarget.Secret), 9, AgentPermissions.All).Success);
        Assert.AreEqual(3, target.Secret);
        Assert.IsFalse(AgentMethodInvoker.DiscoverMethods(target, permissions: AgentPermissions.All)
            .Any(static m => m.Name == nameof(PermissionTarget.HiddenMethod)));
        Assert.IsFalse(AgentMethodInvoker.Invoke(target, nameof(PermissionTarget.HiddenMethod)).Success);
        Assert.IsTrue(AgentMethodInvoker.DiscoverMethods(target, permissions: AgentPermissions.All)
            .Any(static m => m.Name == nameof(PermissionTarget.VisibleMethod)));
    }

    [TestMethod]
    public void ANoneTypeIsAbsentFromTheTree()
    {
        Assert.IsNull(AIContextDirectory.Shared.PathFor(typeof(HiddenPermissionTarget).FullName!));
        Assert.AreEqual(0, AgentPropertyAccessor.DiscoverProperties(new HiddenPermissionTarget(), permissions: AgentPermissions.All).Count);
        Assert.AreEqual(0, AgentContextReader.GetContexts(typeof(HiddenPermissionTarget), AgentLanguages.English).Length);
    }

    [TestMethod]
    public void ANoneEnumMemberIsAbsentFromTheEnumTable()
    {
        var path = AIContextDirectory.Shared.PathFor(typeof(PermissionMode).FullName!)!;
        var names = AIContextDirectory.Shared.Members(path, "Members", AgentPermissions.All)
            .Select(static m => m.Name).ToArray();
        CollectionAssert.Contains(names, nameof(PermissionMode.Open));
        CollectionAssert.DoesNotContain(names, nameof(PermissionMode.Secret));
    }

    [TestMethod]
    public void ResourcePermissionsReachTheCompiledTree()
    {
        var entry = AIContextDirectory.Shared.Entry(
            AIContextDirectory.Shared.PathFor(typeof(PermissionXmlModel).FullName!)!,
            AgentPermissions.Observe);
        Assert.IsNotNull(entry);
        Assert.AreEqual(AgentPermissions.Observe, entry!.RequiredPermissions);

        var observable = AIContextDirectory.Shared.MembersAcross(
            typeof(PermissionXmlModel).FullName!, "Properties", AgentPermissions.Observe);
        CollectionAssert.Contains(observable.Select(static m => m.Name).ToArray(), nameof(PermissionXmlModel.Plain));
        CollectionAssert.DoesNotContain(observable.Select(static m => m.Name).ToArray(), nameof(PermissionXmlModel.Hidden));

        var all = AIContextDirectory.Shared.MembersAcross(
            typeof(PermissionXmlModel).FullName!, "Properties", AgentPermissions.All);
        CollectionAssert.DoesNotContain(all.Select(static m => m.Name).ToArray(), nameof(PermissionXmlModel.Hidden));
    }
}
