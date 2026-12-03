using Content.Shared._CorvaxGoob.Skills;
using Content.Shared._EinsteinEngines.Silicon.Components;
using Content.Shared._Shitmed.CCVar;
using Content.Shared._Shitmed.Medical.Surgery.Tools;
using Content.Shared.Verbs;
using Robust.Shared.Configuration;
using Robust.Shared.Utility;

namespace Content.Shared._Shitmed.Medical.Surgery;

public abstract partial class SharedSurgerySystem
{
    [Dependency] private readonly IConfigurationManager _config = default!;
    [Dependency] private readonly SharedSkillsSystem _skills = default!; // CorvaxGoob

    private EntityQuery<SurgeryTargetComponent> _targetQuery;

    private bool _noSelfOperate;

    private void InitializeStart()
    {
        _targetQuery = GetEntityQuery<SurgeryTargetComponent>();

        SubscribeLocalEvent<SurgeryToolComponent, GetVerbsEvent<UtilityVerb>>(OnUtilityVerb);

        // cvar is yes var is no, invert it
        Subs.CVar(_config, SurgeryCVars.CanOperateOnSelf, x => _noSelfOperate = !x, true);
    }

    private void AttemptStartSurgery(Entity<SurgeryToolComponent> ent, EntityUid user, EntityUid target)
    {
        if (!IsLyingDown(target, user))
            return;

        if (!CanOperateOn(user, target)) // Corvinella - moved the check into CanOperateOn
        {
            _popup.PopupEntity(Loc.GetString("surgery-error-self-surgery"), user, user); // Client -> Entity // CorvaxGoob
            return;
        }

        _ui.OpenUi(target, SurgeryUIKey.Key, user);
        RefreshUI(target);
    }

    /// <summary>
    /// Corvinella - false if the self surgery rule forbids <paramref name="user"/> to operate on <paramref name="target"/>.
    /// </summary>
    public bool CanOperateOn(EntityUid user, EntityUid target)
    {
        return !_noSelfOperate || user != target
            // CorvaxGoob-start: SelfOperate who has SelfSurgery skill
            || _skills.HasSkill(user, Skills.SelfSurgery);
            // CorvaxGoob-end
    }

    /// <summary>
    /// Corvinella - opens the surgery menu of <paramref name="target"/> without a tool and without the lying down
    /// check (the "emergency help" verb of the special traumas; only crude surgeries work standing / on yourself).
    /// </summary>
    public void OpenSurgeryUi(EntityUid user, EntityUid target)
    {
        if (!_targetQuery.HasComp(target))
            return;

        _ui.OpenUi(target, SurgeryUIKey.Key, user);
        RefreshUI(target);
    }

    private void OnUtilityVerb(Entity<SurgeryToolComponent> ent, ref GetVerbsEvent<UtilityVerb> args)
    {
        var target = args.Target;
        if (!args.CanInteract
            || !args.CanAccess
            || !_targetQuery.HasComp(target))
            return;

        var user = args.User;

        var verb = new UtilityVerb()
        {
            Act = () => AttemptStartSurgery(ent, user, target),
            Icon = new SpriteSpecifier.Texture(new("/Textures/_Shitmed/Interface/Examine/scalpel.png")),
            Text = Loc.GetString("surgery-verb-text"),
            Message = Loc.GetString("surgery-verb-message"),
            DoContactInteraction = true
        };

        args.Verbs.Add(verb);
    }
}
