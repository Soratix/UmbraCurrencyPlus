using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace Umbra.CurrencyPlus;

/// <summary>Une monnaie proposée dans le sélecteur, avec le titre (déjà traduit) de son groupe.</summary>
public sealed record CatalogEntry(uint ItemId, string Name, uint IconId, string Group);

/// <summary>État courant d'une monnaie, lu dans le jeu.</summary>
public sealed record CurrencyState(uint ItemId, string Name, uint IconId, int Count, int Cap)
{
    public float Ratio => Cap > 0 ? (float)Count / Cap : 0f;
}

public static class Currencies
{
    public const uint Gil              = 1;
    public const uint Poetics          = 28;
    public const uint BiColorGemstones = 26807;

    /// <summary>Sceaux de Grande Compagnie : Maelstrom (1) → 20, Deux Vipères (2) → 21, Immortels (3) → 22.</summary>
    public static uint GrandCompanySeal(uint grandCompanyId) => grandCompanyId is >= 1 and <= 3 ? grandCompanyId + 19 : 0;

    public static bool IsGrandCompanySeal(uint itemId) => itemId is 20 or 21 or 22;

    public const uint Ventures = 21072;
    public const uint Mgp      = 29;

    /// <summary>
    /// Groupes fixes, dans l'ordre de la fenêtre « Devises » du jeu (onglets Commun, Combats, Autres).
    /// Clé de traduction du titre → monnaies dans l'ordre du jeu. Les tribus et les mémoquartz sont lus dans les données.
    /// </summary>
    private static readonly (string Key, uint[] Ids)[] BattleGroups = [
        ("Group.PvP", [25, 36656]),            // marques de loup, cristaux-trophées
        ("Group.Hunts", [27, 10307, 26533]),   // insignes allié, Centurio, de chasse
        ("Group.Fate", [26807]),               // gemmes bicolores
    ];

    private static readonly (string Key, uint[] Ids)[] OtherGroups = [
        ("Group.CrafterScrips", [33913, 41784]),   // assignats mauves, orange
        ("Group.GathererScrips", [33914, 41785]),
        ("Group.Skybuilders", [28063]),
    ];

    /// <summary>Valeur de config par défaut : poétique, mémoquartz limité, sceaux, gemmes bicolores.</summary>
    public const string DefaultTracked = "default";

    public static List<uint> DefaultIds() => [
        Poetics,
        LimitedTomestone,
        GrandCompanySeal(Framework.Service<IPlayer>().GrandCompanyId),
        BiColorGemstones,
    ];

    private static uint? _limitedTome;

    /// <summary>Mémoquartz limité de la saison (Tomestones = 3 dans TomestonesItem).</summary>
    public static uint LimitedTomestone => _limitedTome ??= Framework.Service<IDataManager>()
        .GetExcelSheet<TomestonesItem>()
        .FirstOrDefault(r => r.Tomestones.RowId == 3).Item.RowId;

    /// <summary>
    /// Toutes les monnaies de la fenêtre « Devises » du jeu, rangées comme elle : Commun (gils, sceaux de sa
    /// Grande Compagnie, jetons de tâche, PGS), mémoquartz de la saison, récompenses JcJ, insignes, ALÉA,
    /// assignats, tribus alliées par extension, puis les autres monnaies connues de CurrencyManager.
    /// Les monnaies déjà suivies sont toujours listées, pour pouvoir les retirer. À appeler sur le thread du jeu.
    /// </summary>
    public static unsafe List<CatalogEntry> Catalog(IEnumerable<uint> tracked)
    {
        var data  = Framework.Service<IDataManager>();
        var items = data.GetExcelSheet<Item>();

        HashSet<uint> trackedIds = tracked.ToHashSet();
        HashSet<uint> seen       = [0];
        List<CatalogEntry> result = [];

        void Add(uint id, string group, List<CatalogEntry>? into = null)
        {
            if (!seen.Add(id)) return;
            var item = items.GetRowOrDefault(id);
            if (item == null) return;
            string name = item.Value.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) return;
            (into ?? result).Add(new(id, name, item.Value.Icon, group));
        }

        void AddGroups((string Key, uint[] Ids)[] groups)
        {
            foreach (var (key, ids) in groups) {
                foreach (uint id in ids) Add(id, Strings.T(key));
            }
        }

        // Commun : comme le jeu, seulement les sceaux de la Grande Compagnie du personnage.
        uint seal = GrandCompanySeal(Framework.Service<IPlayer>().GrandCompanyId);
        string common = Strings.T("Group.Common");
        foreach (uint id in new[] { Gil, seal, Ventures, Mgp }) Add(id, common);

        // Mémoquartz de la saison : poétique (1), non limité (2), limité (3). Les anciens n'ont plus
        // de boutique : écartés, sauf s'ils sont suivis.
        var tomes = data.GetExcelSheet<TomestonesItem>().Where(r => r.Item.RowId != 0).ToList();
        string tomeGroup = Strings.T("Group.Tomestones");
        foreach (var r in tomes.Where(r => r.Tomestones.RowId is 1 or 2 or 3).OrderBy(r => r.Tomestones.RowId)) Add(r.Item.RowId, tomeGroup);
        foreach (var r in tomes.Where(r => trackedIds.Contains(r.Item.RowId))) Add(r.Item.RowId, tomeGroup);
        foreach (var r in tomes) seen.Add(r.Item.RowId);

        AddGroups(BattleGroups);
        AddGroups(OtherGroups);

        // Tribus alliées : par extension, dans l'ordre de la feuille (celui du jeu).
        foreach (var tribe in data.GetExcelSheet<BeastTribe>().Where(t => t.CurrencyItem.RowId != 0).OrderBy(t => t.Expansion.RowId).ThenBy(t => t.RowId)) {
            string expansion = tribe.Expansion.ValueNullable?.Name.ExtractText() ?? "";
            Add(tribe.CurrencyItem.RowId, Strings.T("Group.Tribes", expansion));
        }

        // Autres : le reste de ce que connaît CurrencyManager, plus les monnaies suivies.
        HashSet<uint> others = [..trackedIds];
        var cm = CurrencyManager.Instance();
        if (cm != null) {
            foreach (uint id in cm->ItemBucket.Keys) others.Add(id);
            foreach (uint id in cm->ContentItemBucket.Keys) others.Add(id);
            foreach (var special in cm->SpecialItemBucket.Values) others.Add(cm->GetItemIdBySpecialId(special.SpecialId));
        }

        string otherGroup = Strings.T("Group.Other");
        var    rest       = new List<CatalogEntry>();
        foreach (uint id in others) {
            if (seen.Contains(id)) continue;
            if (IsGrandCompanySeal(id) && !trackedIds.Contains(id)) continue; // sceaux d'une autre Grande Compagnie
            Add(id, otherGroup, rest);
        }

        result.AddRange(rest.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>Lit la quantité et le plafond d'une monnaie. À appeler sur le thread du jeu.</summary>
    public static unsafe CurrencyState? Read(uint itemId)
    {
        if (itemId == 0) return null;

        var data = Framework.Service<IDataManager>();
        var item = data.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        if (item == null) return null;

        int count = Framework.Service<IPlayer>().GetItemCount(itemId);
        int cap   = (int)item.Value.StackSize;

        var cm = CurrencyManager.Instance();
        if (cm != null && cm->HasItem(itemId)) {
            uint max = cm->GetItemMaxCount(itemId);
            if (max > 0) cap = (int)max;
        }

        if (IsGrandCompanySeal(itemId)) {
            var ps = PlayerState.Instance();
            if (ps != null) {
                var rank = data.GetExcelSheet<GrandCompanyRank>().GetRowOrDefault(ps->GetGrandCompanyRank());
                if (rank != null) cap = (int)rank.Value.MaxSeals;
            }
        }

        return new(itemId, item.Value.Name.ExtractText(), item.Value.Icon, count, cap);
    }
}
