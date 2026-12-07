using Keel.Criteria;
using Keel.Logic;

namespace DemoCenter.Module;

#region demo:machine
/// <summary>Draft → Submitted → Approved / Rejected. Each transition is the action <c>Demo.LeaveRequest.StateMachine.Status.{Name}</c>.</summary>
public sealed class LeaveRequestStateMachine : EntityStateMachine<LeaveRequest, LeaveStatus>
{
    public override void Configure(StateMachineBuilder<LeaveRequest, LeaveStatus> sm) => sm
        .Member(LeaveRequest.Fields.Status, r => r.Status, (r, s) => r.Status = s)
        .Initial(LeaveStatus.Draft)
        .State(LeaveStatus.Draft, "gray")
        .State(LeaveStatus.Submitted, "blue")
        .State(LeaveStatus.Approved, "green", final: true)
        .State(LeaveStatus.Rejected, "red", final: true)
        // Guards are criteria, evaluated in SQL: a request without days cannot be submitted.
        .Transition("Submit", LeaveStatus.Draft, LeaveStatus.Submitted,
            t => t.When(Crit.Gt(LeaveRequest.Fields.Days, Operand.Of(0))).Icon("send"))
        .Transition("Approve", LeaveStatus.Submitted, LeaveStatus.Approved, t => t.Icon("check"))
        .Transition("Reject", LeaveStatus.Submitted, LeaveStatus.Rejected,
            t => t.RequireReason().Icon("x").Confirmation("Reject this leave request?"))
        .Transition("Withdraw", LeaveStatus.Submitted, LeaveStatus.Draft, t => t.Icon("arrow-back-up"));
}
#endregion
