using System.Collections.Immutable;
using Keywarden.Core.Vault;

namespace Keywarden.Core.Transfer;

/// <param name="Line">CSV 為試算表的列號（標題是第 1 列）；加密檔為第幾筆。</param>
public sealed record ImportRow(int Line, CredentialEntry Entry);
public sealed record ImportSource(ImmutableArray<ImportRow> Rows, ImmutableArray<EnvironmentDef> Environments);
public enum ConflictChoice { Skip, Overwrite }
public sealed record ImportConflict(ImportRow Incoming, CredentialEntry Existing);

/// <summary>匯入檔格式不符；訊息可直接顯示給使用者。</summary>
public sealed class ImportFormatException(string message) : Exception(message);

/// <summary>匯入預覽。Build 不變更任何資料，Apply 一次產生完整結果。</summary>
public sealed record ImportPlan(ImmutableArray<ImportRow> New, ImmutableArray<ImportConflict> Conflicts,
    ImmutableArray<string> Errors, ImmutableArray<EnvironmentDef> NewEnvironments)
{
    const string UnknownEnvironmentColor = "#5B5FC7";

    public static ImportPlan Build(VaultData current, ImportSource source)
    {
        var added = ImmutableArray.CreateBuilder<ImportRow>();
        var conflicts = ImmutableArray.CreateBuilder<ImportConflict>();
        var errors = ImmutableArray.CreateBuilder<string>();
        var environments = ImmutableArray.CreateBuilder<EnvironmentDef>();
        var existing = current.Entries.ToDictionary(EntryKey.Of);
        var seen = new Dictionary<string, int>();

        // 外來檔案不能放寬核准設定，沒見過的環境一律每次都問
        void AddEnvironment(string name, string color)
        {
            if (current.FindEnvironment(name) is null && environments.All(e => EntryKey.Normalize(e.Name) != EntryKey.Normalize(name)))
                environments.Add(new(name.Trim(), color, true));
        }

        foreach (var env in source.Environments) AddEnvironment(env.Name, env.Color);
        foreach (var row in source.Rows)
        {
            var key = EntryKey.Of(row.Entry);
            if (string.IsNullOrWhiteSpace(row.Entry.Name)) errors.Add(T("第 {0} 列：名稱不能空白", row.Line));
            else if (string.IsNullOrWhiteSpace(row.Entry.Environment)) errors.Add(T("第 {0} 列：環境不能空白", row.Line));
            else if (!seen.TryAdd(key, row.Line)) errors.Add(T("第 {0} 列：與第 {1} 列重複", row.Line, seen[key]));
            else
            {
                AddEnvironment(row.Entry.Environment, UnknownEnvironmentColor);
                if (existing.TryGetValue(key, out var match)) conflicts.Add(new(row, match));
                else added.Add(row);
            }
        }
        return new(added.ToImmutable(), conflicts.ToImmutable(), errors.ToImmutable(), environments.ToImmutable());
    }

    public VaultData Apply(VaultData current, IReadOnlyDictionary<int, ConflictChoice> choicesByLine)
    {
        var result = NewEnvironments.Aggregate(current, (d, e) => d.UpsertEnvironment(null, e));
        foreach (var conflict in Conflicts)
        {
            if (!choicesByLine.TryGetValue(conflict.Incoming.Line, out var choice))
                throw new InvalidOperationException(T("第 {0} 列還沒選擇覆蓋或略過", conflict.Incoming.Line));
            if (choice != ConflictChoice.Overwrite) continue;
            var entry = conflict.Incoming.Entry;
            // 舊檔案沒有類別，空白不代表要清掉
            result = result.Upsert(entry with { Id = conflict.Existing.Id, Category = string.IsNullOrWhiteSpace(entry.Category) ? conflict.Existing.Category : entry.Category });
        }
        return New.Aggregate(result, (d, r) => d.Upsert(r.Entry with { Id = "" }));
    }
}
