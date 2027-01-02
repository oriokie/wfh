namespace Workforce;

public static class BulkInvites
{
    public static int SaveEmails(State s, IReadOnlyDictionary<string, string> emails, string reason)
    {
        if (!s.Me.Admin) throw new RuleException("Administrator access is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 300)
            throw new RuleException("Give the change reason or reconciliation reference, up to 300 characters.");
        int changed = 0;
        foreach (var (personId, raw) in emails)
        {
            var person = s.Person(personId);
            var email = EmailSignIn.Normalize(raw);
            email = email.Length == 0 ? null : email;
            if (email != null && !Administration.ValidEmail(email))
                throw new RuleException($"{person.Name}: enter a valid email address.");
            if (email != null && s.People.Any(p => p.Id != person.Id && p.Email == email))
                throw new RuleException($"{person.Name}: this email address is already assigned.");
            if (person.Email == email) continue;
            person.Email = email;
            if (person.Subject == "") person.Subject = Person.NewLocalSubject();
            changed++;
        }
        if (changed > 0) s.Audit("Emails updated", $"{changed} people · {reason.Trim()}");
        return changed;
    }

    public static bool Placeholder(string? email) =>
        email != null && email.EndsWith("@wfh.local", StringComparison.OrdinalIgnoreCase);
}
