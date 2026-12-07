using Keel.Views;

namespace DemoCenter.Module;

#region demo:layout
/// <summary>The employee form in C#: groups, tabs, columns, spacers, a collection inside a tab and <c>Rest()</c> for the remainder.</summary>
public sealed class EmployeeViews : EntityViews<Employee>
{
    public override void Configure(ViewsBuilder v)
    {
        v.Detail(d => d.Columns(2)
            .Group("Person", g => g.Columns(3)
                .Item(Employee.Fields.FullName, span: 2).Item(Employee.Fields.PhotoId)
                .Items(Employee.Fields.Email, Employee.Fields.Phone).Space())
            .Group("Job", g => g.Columns(2).Items(Employee.Fields.Department, Employee.Fields.JobTitle, Employee.Fields.HiredOn, Employee.Fields.Salary))
            .Tabs("More", t => t
                .Tab("Contracts", c => c.Collection("Contracts"))
                .Tab("Notes", n => n.Item(Employee.Fields.Notes, span: 2)))
            .Rest());
        v.List(l => l.Columns(Employee.Fields.PhotoId, Employee.Fields.FullName, Employee.Fields.Department, Employee.Fields.JobTitle,
            Employee.Fields.Salary, Employee.Fields.HiredOn).SortBy(Employee.Fields.FullName));
    }
}
#endregion
