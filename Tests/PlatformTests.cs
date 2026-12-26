using Google.OrTools.Sat;

namespace Workforce.Tests;

public class PlatformTests
{
    [Fact]
    public void NativeSolverCanAssignOneQualifiedPerson()
    {
        Scheduling.VerifyRuntime();
        var model = new CpModel();
        var seat = model.NewBoolVar("position");
        model.Add(seat == 1);
        using var solver = new CpSolver();
        Assert.Equal(CpSolverStatus.Optimal, solver.Solve(model));
        Assert.True(solver.BooleanValue(seat));
    }
}
