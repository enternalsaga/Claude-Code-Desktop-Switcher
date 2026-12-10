using Switcher.Core;

namespace Switcher;

[Bridge("quota.all")] public sealed record QuotaAllRequest : IRequest<QuotaAllResult>;
public sealed record QuotaAllResult(IReadOnlyList<ProfileQuota> Quotas);

public static class QuotaEndpoints
{
    // one instance, so a usage file is parsed again only when it changes
    private static readonly QuotaService Quotas = new();

    public static void Register(Dispatcher calls) =>
        calls.Handle<QuotaAllRequest, QuotaAllResult>(_ => Task.Run(ReadAll));

    private static QuotaAllResult ReadAll()
    {
        var all = ProfilesList.Local();
        return new(all.Get(skipStatus: true)
            .Select(p => Quotas.Read("claude", new QuotaProfile(p.Id, p.Name, all.UsageDirs(p)), DateTime.UtcNow)).ToList());
    }
}
