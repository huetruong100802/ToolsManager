using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Execution;

public enum PolicyOutcome { Allow, RequireApproval, Deny }

public sealed record PolicyDecision(PolicyOutcome Outcome, string Reason, string Version);

public enum WorkerCheckResult { Ok, NotFound, Revoked, ActionNotProvided }

/// <summary>Quyết định quyền ở Control Plane; policy_version = "g1-1" (plan §5.5).</summary>
public sealed class PolicyEngine
{
    public const string PolicyVersion = "g1-1";

    /// <summary>Bước 3–5 của plan §5.5 (bước 1–2: <see cref="ParamValidator"/> và <see cref="CheckWorker"/>).</summary>
    public PolicyDecision Decide(Principal p, CatalogAction a)
    {
        if (p.IsAgent && a.Risk >= RiskClass.Modify)
            return new PolicyDecision(PolicyOutcome.Deny, $"agent may not request risk {a.Risk}", PolicyVersion);

        if (a.RequiresApproval)
            return new PolicyDecision(PolicyOutcome.RequireApproval, "action requires approval", PolicyVersion);

        if (p.IsAgent && a.Risk > RiskClass.Read)
            return new PolicyDecision(PolicyOutcome.RequireApproval, $"agent request with risk {a.Risk} requires approval", PolicyVersion);

        return new PolicyDecision(PolicyOutcome.Allow, "allowed", PolicyVersion);
    }

    /// <summary>Bước 2: Worker tồn tại, chưa revoke và capability snapshot có action@version (discovered != authorized).</summary>
    public WorkerCheckResult CheckWorker(WorkerRecord? worker, CatalogAction a)
    {
        if (worker is null) return WorkerCheckResult.NotFound;
        if (worker.Status != WorkerStatus.Active) return WorkerCheckResult.Revoked;
        return WorkerStore.Provides(worker.CapabilitiesJson, a.ActionId, a.Version)
            ? WorkerCheckResult.Ok
            : WorkerCheckResult.ActionNotProvided;
    }

    /// <summary>Approve/Deny chỉ dành cho principal Human; Agent không bao giờ approve được (A-16).</summary>
    public static bool CanDecideApproval(Principal p) => p.IsHuman;
}
