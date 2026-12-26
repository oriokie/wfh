namespace Workforce.Tests;

public sealed class SchedulingTests
{
    private static readonly DateOnly Monday = new(2030,3,4);
    private const string Unit = "u";

    private static State Scenario(int count = 4)
    {
        var s = new State { Now = Monday.ToDateTime(new TimeOnly(8, 0)), UtcNow = Monday.ToDateTime(new TimeOnly(8, 0)) };
        s.Units.Add(new() { Id = Unit, Name = "Test", WfhCap = 1, MaxAway = count, MinOffice = 1, MinStaff = 1 });
        for (int i = 0; i < count; i++)
            s.People.Add(new Person { Id = i.ToString(), UnitId = Unit, Skills = ["Inputter", "Maker", "Review"],
                Access = i == 0 ? "Supervisor" : i == 1 ? "Manager" : "Employee" });
        foreach (var name in new[] { "Inputter", "Maker" })
            s.Roles.Add(new() { Id = name, Name = name, Skill = name, UnitId = Unit });
        s.Me = s.People[0];
        return s;
    }

    private static Request Remote(string who, DateOnly? date = null) =>
        new() { PersonId = who, Status = "Confirmed", Kind = "WFH", Dates = [date ?? Monday] };

    [Fact]
    public void Rotation_preference_changes_the_tiebreak_without_raising_daily_limits()
    {
        var s = Scenario(2);
        s.Roles.RemoveAt(1);
        s.People[1].MaxMinutes = 240;
        s.Duties.Add(new() { UnitId=Unit, RoleId="Inputter", Date=Monday.AddDays(-7), PersonId="0", Status="Published" });
        string Assigned() => Assert.Single(Scheduling.Evaluate(s,Monday,Unit,revise:true).Duties).PersonId;
        Assert.Equal("0",Assigned());
        s.Policy.PreferRotation=true;
        Assert.Equal("1",Assigned());
        s.People[1].MaxMinutes = 120;
        Assert.Equal("0",Assigned());
    }

    [Fact]
    public void Distinct_people_are_required_even_when_every_role_has_a_candidate()
    {
        var s = Scenario(3);
        s.People[2].Skills.Clear();
        s.Requests.Add(Remote("1"));
        Assert.Contains("Distinct", Scheduling.Check(s, Monday, Unit));
        s.Roles[1].OnSite = false;
        Assert.Null(Scheduling.Check(s, Monday, Unit));
    }

    [Fact]
    public void Exhaustive_three_person_skill_matrix_matches_independent_enumeration()
    {
        var s = Scenario(3);
        for (int mask = 0; mask < 64; mask++)
        {
            bool Can(int person, int skill) => (mask & 1 << (person * 2 + skill)) != 0;
            for (int p = 0; p < 3; p++)
                s.People[p].Skills = s.Roles.Where((_, i) => Can(p, i)).Select(x => x.Skill).ToList();
            bool independent = Enumerable.Range(0, 3).Any(i => Can(i, 0) &&
                Enumerable.Range(0, 3).Any(j => i != j && Can(j, 1)));
            Assert.Equal(independent, Scheduling.Check(s, Monday, Unit) is null);
        }
    }

    [Fact]
    public void Boundaries_expiry_and_incompatible_duties_apply_to_every_interval()
    {
        var s = Scenario(2);
        s.People[1].QualifiedUntil = Monday;
        var tuesday = Monday.AddDays(1);
        Assert.Null(Scheduling.Check(s, Monday, Unit));
        Assert.NotNull(Scheduling.Check(s, tuesday, Unit));
        s.Roles[1].Start = s.Roles[0].End;
        s.Roles[1].End = s.Roles[1].Start + 60;
        Assert.Null(Scheduling.Check(s, tuesday, Unit));
        s.Roles[1].Incompatible.Add(s.Roles[0].Id);
        Assert.NotNull(Scheduling.Check(s, tuesday, Unit));
    }

    [Fact]
    public void Dated_role_and_shift_headcount_have_precedence_over_soft_goals()
    {
        var s = Scenario(3);
        s.Roles.Add(new() { Name = "Extra", UnitId = Unit, Skill = "Maker", Date = Monday });
        s.People[2].Start = 600;
        Assert.NotNull(Scheduling.Check(s, Monday, Unit));
        Assert.Null(Scheduling.Check(s, Monday.AddDays(1), Unit));
        s.Rules.Add(new() { Date = Monday.AddDays(1), UnitId = Unit, MinOffice = 3 });
        Assert.Contains("Staffing", Scheduling.Check(s, Monday.AddDays(1), Unit));
    }

    [Fact]
    public void Unknown_solver_status_cannot_authorize_a_booking()
    {
        var s = Scenario();
        var result = Scheduling.Evaluate(s, Monday, Unit, seconds: 0);
        Assert.StartsWith("Incomplete", result.Error);
        Assert.Empty(result.Duties);
    }

    [Fact]
    public void Week_identifies_qualified_bottleneck_with_enough_nominal_slots()
    {
        var s = Scenario(4);
        s.People[0].WorkDays = [1];
        s.People[1].WorkDays = [1];
        var result = Scheduling.Week(s, Monday);
        Assert.Null(result.Error);
        Assert.Equal(5, result.Places);
        Assert.Equal(4, result.Eligible);
        Assert.Equal(1, result.Served); // Only Monday leaves enough distinct people on site.
        Assert.True(result.Optimal);
        Assert.Empty(s.Requests);
    }

    [Fact]
    public void Holiday_and_unit_limits_reduce_weekly_capacity_without_writing_bookings()
    {
        var s = Scenario(5);
        s.Rules.Add(new() { Date = Monday, Closed = true });
        var result = Scheduling.Week(s, Monday);
        Assert.Null(result.Error);
        Assert.Equal((4, 4, 5), (result.Places, result.Served, result.Eligible));
        var trial = Scheduling.Week(s, Monday, trialUnit: Unit, trialCap: 2);
        Assert.Equal(5, trial.Served);
        Assert.Empty(s.Requests);
        Assert.Equal(1, s.Unit(Unit).WfhCap);
    }

    [Fact]
    public void Baseline_and_remaining_capacity_are_distinct()
    {
        var s = Scenario(4);
        s.People[0].WorkDays = [1];
        s.Requests.Add(Remote("2"));
        Assert.Equal(4, Scheduling.Week(s, Monday, baseline: true).Served);
        Assert.Equal(3, Scheduling.Week(s, Monday).Served);
        Assert.Single(s.Requests);
    }

    [Fact]
    public void Daily_and_weekly_caps_are_checked_even_outside_the_booking_form()
    {
        var s = Scenario();
        s.Requests.Add(Remote("1"));
        s.Requests.Add(Remote("1", Monday.AddDays(1)));
        Assert.Contains("weekly", Scheduling.Check(s, Monday, Unit));
        s.Requests[1] = Remote("2");
        Assert.Contains("limit", Scheduling.Check(s, Monday, Unit));
    }

    [Fact]
    public void Roster_rebalances_across_the_week_and_minimizes_change()
    {
        var s = Scenario();
        var d = Scheduling.Draft(s, Unit, Monday, 2);
        Assert.True(d.Optimal);
        Assert.Equal(4, d.Duties.Select(r => r.PersonId).Distinct().Count());
        Scheduling.Publish(s, Unit, Monday, 2);
        Assert.Equal(4, s.Notices.Count);
        var updated = Scheduling.Draft(s, Unit, Monday, 2);
        foreach (var duty in d.Duties)
            Assert.Contains(updated.Duties, x => x.Date == duty.Date && x.PersonId == duty.PersonId && x.RoleId == duty.RoleId);
        Scheduling.Publish(s, Unit, Monday, 2);
        Assert.Equal(4, s.Notices.Count);
    }

    [Fact]
    public void Pin_edit_signoff_and_publication_revalidate_fresh_inputs()
    {
        var s = Scenario();
        s.Policy.PublicationReview = true;
        var original = Scheduling.Draft(s, Unit, Monday, 1);
        var edited = Scheduling.Draft(s, Unit, Monday, 1, original.Duties[0].Id, "3");
        var pinned = Assert.Single(edited.Duties, d => d.Pinned);
        Assert.Equal("3", pinned.PersonId);
        Assert.Throws<RuleException>(() => Scheduling.Draft(s, Unit, Monday, 1, edited.Duties.Single(d => !d.Pinned).Id, "3"));
        Assert.Throws<RuleException>(() => Scheduling.Publish(s, Unit, Monday, 1, true));
        s.Me = s.People[1];
        s.Requests.Add(Remote("3"));
        Assert.Throws<RuleException>(() => Scheduling.Publish(s, Unit, Monday, 1, true));
        Assert.DoesNotContain(s.Duties, d => d.Status == "Published");
        s.Requests.Clear();
        Scheduling.Publish(s, Unit, Monday, 1, true);
        s.Requests.Add(Remote("3"));
        Assert.NotNull(Scheduling.Check(s, Monday, Unit));
    }

    [Fact]
    public void Task_recommendations_respect_skills_confirmed_work_and_actual_effort()
    {
        var s = Scenario();
        s.People[0].Skills.Remove("Review");
        s.People[1].MaxMinutes = 90;
        var task = Scheduling.SaveTask(s, new() { Name="Review file", UnitId=Unit, Date=Monday, Count=2,
            Start=780, End=900, Skill="Review" });
        var recommendation = Scheduling.Recommend(s, task);
        Assert.Null(recommendation.Error);
        Assert.Equal(new[] { "2", "3" }, recommendation.Team.Order());
        Assert.Throws<RuleException>(() => Scheduling.ConfirmTask(s, task.Id, ["1","2"]));
        Scheduling.ConfirmTask(s, task.Id, recommendation.Team);
        var second = Scheduling.SaveTask(s, new() { Name="Second job", UnitId=Unit, Date=Monday, Count=1,
            Start=780, End=900, Skill="Review" });
        Assert.NotNull(Scheduling.Recommend(s, second).Error);
        var day = Assert.Single(Scheduling.Forecast(s, Monday, 1));
        Assert.Equal(240, day.ConfirmedMinutes);
        Assert.Equal(120, day.AtRiskMinutes);
        Assert.Equal(day, Scheduling.Forecast(s, Monday, 7)[0]);
        Assert.Throws<RuleException>(() => Scheduling.CompleteTask(s, task.Id, 220));
        s.Now = s.Now.AddHours(6);
        Scheduling.CompleteTask(s, task.Id, 220);
        Assert.Equal(220, task.ActualMinutes);
        Assert.Equal("Completed", task.Status);
        Assert.NotNull(task.CompletedAt);
    }

    [Fact]
    public void Drafts_compete_in_priority_order_without_reserving_staff()
    {
        var s = Scenario(2);
        foreach (var priority in new[] { 3, 1 })
            Scheduling.SaveTask(s, new() { Name = $"Priority {priority}", UnitId = Unit, Date = Monday, Count = 2, Priority = priority });
        var row = Assert.Single(Scheduling.Forecast(s, Monday, 1));
        Assert.Contains("Priority 3", row.Warning);
        Assert.Equal((240, 120), (row.DraftMinutes, row.AtRiskMinutes));
        Assert.Null(Scheduling.Check(s, Monday, Unit));
        Assert.All(s.Tasks, t => Assert.Empty(t.People));
    }

    [Fact]
    public void Employee_cannot_schedule_publish_or_view_the_unit_forecast()
    {
        var s = Scenario();
        s.Me = s.People[2];
        Assert.Throws<RuleException>(() => Scheduling.Draft(s, Unit, Monday, 1));
        Assert.Throws<RuleException>(() => Scheduling.Publish(s, Unit, Monday, 1));
        Assert.Throws<RuleException>(() => Scheduling.SaveTask(s, new() { UnitId = Unit }));
        Assert.Empty(Scheduling.Forecast(s, Monday, 7));
    }

    [Fact]
    public void Emergency_can_be_repaired_by_releasing_the_task_with_a_reason()
    {
        var s = Scenario();
        var task = Scheduling.SaveTask(s, new() { Name="Report", UnitId=Unit, Date=Monday, Count=1 });
        var team = Scheduling.Recommend(s, task).Team;
        Scheduling.ConfirmTask(s, task.Id, team);
        var unavailable = team.Single();
        s.Requests.Add(new() { Kind="Leave", PersonId=unavailable, Dates=[Monday], Status="Planned", Emergency=true });
        Assert.NotNull(Scheduling.Check(s, Monday, Unit));
        Assert.Throws<RuleException>(() => Scheduling.ReturnTask(s, task.Id, ""));
        s.Me = s.People[3];
        Assert.Throws<RuleException>(() => Scheduling.ReturnTask(s, task.Id, "Reassign"));
        s.Me = s.People[0];
        Scheduling.ReturnTask(s, task.Id, "Reassign after absence");
        Assert.True(task.Status == "Draft" && task.People.Count == 0);
        Assert.Contains(s.History, h => h.Action == "Task returned to draft" && h.Detail.Contains("Reassign after absence"));
        Assert.Contains(s.Notices, n => n.PersonId == unavailable && n.Text.Contains("released"));
        Assert.Null(Scheduling.Check(s, Monday, Unit));
        var alternate = Scheduling.Recommend(s, task);
        Assert.Null(alternate.Error);
        Assert.DoesNotContain(unavailable, alternate.Team);
    }

    [Fact]
    public void Completed_work_uses_daily_minutes_preserves_elapsed_time_and_releases_unused_time()
    {
        var s = Scenario();
        s.Roles.Clear();
        s.People[0].Skills.Add("Special");
        s.People[0].MaxMinutes = 100;
        var task = Scheduling.SaveTask(s, new() { Name="Checks", Skill="Special", UnitId=Unit,
            Date=Monday, Start=540, End=630 });
        Scheduling.ConfirmTask(s, task.Id, ["0"]);
        s.UtcNow = s.Now = Monday.ToDateTime(new TimeOnly(10,0));
        Scheduling.CompleteTask(s, task.Id, 60);
        var next = new WorkItem { Name="Next", UnitId=Unit, Date=Monday, Start=600, End=640, Skill="Special" };
        Assert.Null(Scheduling.Recommend(s, next).Error);
        next.End = 641;
        Assert.NotNull(Scheduling.Recommend(s, next).Error);
        next.Start = 565;
        next.End = 600;
        Assert.NotNull(Scheduling.Evaluate(s, Monday, Unit, additional: [next]).Error);
        Assert.Throws<RuleException>(() => Scheduling.ConfirmTask(s,
            Scheduling.SaveTask(s, next).Id, ["0"]));
    }

    [Fact]
    public void Staggered_shift_gaps_are_checked_even_without_explicit_role_demand()
    {
        var s = Scenario(2);
        s.Roles.Clear();
        s.People[0].End = 720;
        s.People[1].Start = 780;
        Assert.Contains("12:00", Scheduling.Check(s, Monday, Unit));
        s.People[1].Start = 720;
        Assert.Null(Scheduling.Check(s, Monday, Unit));
        s.Requests.Add(Remote("1"));
        Assert.Contains("12:00", Scheduling.Check(s, Monday, Unit));
        s.Unit(Unit).MinOffice = 0;
        Assert.Null(Scheduling.Check(s, Monday, Unit));
        s.Unit(Unit).MinStaff = 2;
        Assert.Contains("09:00", Scheduling.Check(s, Monday, Unit));
    }

    [Fact]
    public void Inactive_units_cannot_commit_assignments()
    {
        var s = Scenario();
        var task = Scheduling.SaveTask(s, new() { Name="Report", UnitId=Unit, Date=Monday });
        var draft = Scheduling.Draft(s, Unit, Monday, 1);
        s.Unit(Unit).Active = false;
        Assert.Throws<RuleException>(() => Scheduling.Draft(s, Unit, Monday, 1));
        Assert.Throws<RuleException>(() => Scheduling.Publish(s, Unit, Monday, 1));
        Assert.Throws<RuleException>(() => Scheduling.ConfirmTask(s, task.Id, ["2"]));
        Assert.All(draft.Duties, d => Assert.Equal("Draft", d.Status));
    }

    [Fact]
    public void Remaining_capacity_excludes_elapsed_shifts_but_keeps_allocated_days()
    {
        var s = Scenario();
        s.Requests.Add(Remote("1"));
        s.Now = Monday.AddDays(4).ToDateTime(new TimeOnly(9, 0));
        Assert.Equal(4, Scheduling.Week(s, Monday, baseline:true).Served);
        Assert.Equal(1, Scheduling.Week(s, Monday).Served);
        s.Now = s.Now.AddMinutes(-1);
        Assert.Equal(2, Scheduling.Week(s, Monday).Served);
    }

    [Fact]
    public void Interrupted_task_releases_only_the_remaining_time()
    {
        var s = Scenario();
        s.Roles.Clear();
        s.People[0].Skills.Add("Special");
        s.People[0].MaxMinutes = 100;
        var task = Scheduling.SaveTask(s, new() { Name="Checks", Skill="Special", UnitId=Unit,
            Date=Monday, Start=540, End=630 });
        Scheduling.ConfirmTask(s, task.Id, ["0"]);
        s.UtcNow = s.Now = Monday.ToDateTime(new TimeOnly(10,0));
        Scheduling.ReturnTask(s, task.Id, "Replan remaining work");
        var left = new WorkItem { Name="Next", UnitId=Unit, Date=Monday, Start=600, End=640, Skill="Special" };
        Assert.Null(Scheduling.Recommend(s, left).Error);
        left.End = 641;
        Assert.NotNull(Scheduling.Recommend(s, left).Error);
        left.Start = 560;
        left.End = 600;
        Assert.NotNull(Scheduling.Evaluate(s, Monday, Unit, additional:[left]).Error);
        Assert.Equal(90, Assert.Single(Scheduling.Forecast(s, Monday, 1)).DraftMinutes);
    }

    [Fact]
    public void Historical_assignments_cannot_be_rewritten_by_rebalancing()
    {
        var s = Scenario();
        var original = Scheduling.Draft(s, Unit, Monday, 1);
        Scheduling.Publish(s, Unit, Monday, 1);
        s.Now = Monday.ToDateTime(new TimeOnly(13, 0));
        var next = Scheduling.Draft(s, Unit, Monday, 1);
        Assert.Equal(original.Duties.Select(x => x.PersonId), next.Duties.Select(x => x.PersonId));
        var seat = next.Duties[0];
        var other = s.People.First(p => p.Id != seat.PersonId);
        Assert.Throws<RuleException>(() => Scheduling.Draft(s, Unit, Monday, 1, seat.Id, other.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",")]
    [InlineData(" ,  , ")]
    public void Missing_role_qualifications_never_turn_into_unrestricted_access(string skill)
    {
        var s = Scenario();
        s.Roles[0].Skill = skill;
        Assert.NotNull(Scheduling.Check(s, Monday, Unit));
    }
}
