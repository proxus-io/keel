using Keel.Events;
using Keel.Logic;

namespace Keel.AspNetCore.Events;

/// <summary>The context of one delivered event: its tenant, the host's services and tenant-scoped system sessions.</summary>
internal sealed class KeelEventContextImpl(KeelRuntime runtime, Guid tenantId, IServiceProvider services) : KeelEventContext
{
    public override Guid TenantId => tenantId;
    public override IServiceProvider Services => services;

    public override IKeelSession CreateSystemSession(string reason) => runtime.CreateSystemSession(tenantId, reason, services);
}
