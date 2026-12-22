// Conceptual C# translation of main_69_colonel.c.
// This reference file is not included in the game's C build.
using System;

namespace Mmx4.Reference;

internal enum ColonelLifecycle
{
    Spawn,
    Active,
    Death
}

internal enum ColonelBehavior
{
    HitReaction,
    StartFight,
    Intro,
    Guard,
    TeleportSlash,
    Dash,
    SaberWaves,
    FlashStrike,
    JumpSlam
}

internal enum ColonelDeathBranch
{
    Defeat,
    Retreat
}

// Timings count game updates unless explicitly noted.
//
// Lifecycle:
// Spawn (warning/effect, then initialize) -> Active -> Death.
//   Spawn variant 0: wait for the warning effect, then enter with port intro.
//   Spawn variant 1: skip the warning effect, then enter with hall intro.
//   Active -- fatal hit --> Defeat (variant 0) or Retreat (variant 1).
//   Defeat -> fall if airborne -> dialogue -> wait -> blink/explosion -> remove.
//   Retreat -> vanish -> wait for player's script -> reappear/dialogue -> vanish
//              -> finish. The retreat path ends the player script but does not
//              run the defeat explosion cleanup.
//
// Active behavior (Behavior is the original unk5; SubState is unk6):
// HitReaction (0) -- resumed by the shared enemy reaction logic.
// StartFight (1) -> Guard (3) -> choose an attack (4..8).
//   Intro selects Port (variant 0) or Hall (variant 1), then returns to Guard.
//   Guard pick -> watch for incoming shots / timeout -> block -> recover -> pick.
//     Pick consumes a byte script: 3 = continue guarding; other values select
//     an attack. 0xFF requests another script.
//   TeleportSlash: vanish -> hidden delay/reposition -> slash -> Guard.
//   Dash: launch and charge across the arena -> brake -> Guard.
//   SaberWaves: repeated low/high waves -> recovery -> Guard.
//   FlashStrike: vanish -> reappear/slide -> strike/flash/hold -> recover -> Guard.
//   JumpSlam: jump/rise/land/drop -> shockwave -> recover -> Guard.
//   Any attack can be interrupted by the main collision/hit path.
//
// Projectiles are separate ShotObj instances (shot id 0x2D), implemented by
// shot_45_colonel_shot.c. Packed kinds used here: 0x00/0x01 = wave (5 px/update,
// or 6 in stage 0xA), launched 69 px to the facing side with subtype-dependent
// vertical offsets; 0x10/0x11 = streak (6 px/update left/right, independent of
// facing), which emits markers every 10 updates after the first 5. Each marker
// waits for its streak to end, then emits a bolt with vertical velocity +8 px/update
// (the shared mover subtracts this from screen Y, so it travels upward).
// 0x40 = stationary slash hitbox (5 updates); 0x50 = spreading shockwave
// (1.5 px/update toward the facing side), which emits smaller waves on animation
// events during its final 15 timer counts. Waves end offscreen (and can collide
// with terrain in stage 0xA); shockwaves end at their animation end; streaks last
// 50 updates; markers end after the bolt spawn; slashes end after 5 updates.
//
// Animation indices selected by this class:
// 0 idle/port introduction; 1 hall introduction; 2 standing/guard/recovery;
// 3 jump; 4 saber-wave stance; 5 slash/swing; 6 vanish/dash start;
// 7 flash-strike attack; 8 flash-strike recovery; 9 guard block;
// 10 airborne defeat; 0x16 port flash; 0x17 saber-wave recovery;
// 0x18 defeat/fall. Indices 0xB-0x15 are defined in the source animation table
// but are not selected by this class.
internal sealed class Colonel
{
    public ColonelLifecycle Lifecycle;
    public ColonelBehavior Behavior;
    public ColonelDeathBranch DeathBranch;
    public int SubState; // unk6; state-local substate (except during Spawn).
    public int SpawnSubState; // unk5 while Lifecycle == Spawn.
    public int Variant; // ext.main_69.state.bytes.variant; supplied as unk2.
    public int DeathSubState; // unk6 while Lifecycle == Death.
    public int IntroRoute; // 0 = port, 1 = hall; selected from Variant.
    public int IntroSubState; // unk7

    public int Hp;
    public int ContactDamage;
    public int InvincibilityTimer;
    public int X { get; set; } // Pixel coordinate; the engine owns position updates.
    public int Y { get; set; } // Pixel coordinate; the engine owns position updates.
    public int PreviousX;
    public int PreviousY;
    public int XSpeed; // 16.16 fixed point: 65536 = 1 pixel/update.
    public int YSpeed; // Positive values move upward in the shared movement helper.
    public int XAcceleration; // 16.16 change to XSpeed per update.
    public int Gravity; // 16.16 change to YSpeed per update.
    public int Facing; // unk15: 0 = left, PLAYER_FACING_RIGHT = right.
    public int BackgroundOffset;
    public int Timer; // unk7C
    public int AnimationTimer; // unk7E
    public int SpriteFlags; // unk42
    public int AirState; // MainObj.air_state; separate from Facing/unk15.
    public int CollisionFlashTimer; // ext.main_69.state.bytes.unk8D
    public int CollisionFlashPhase; // ext.main_69.state.bytes.unk8E
    public int WaveDelay; // ext.main_69.state.bytes.wave_delay
    public int Animation;
    public int AnimationFrame { get; set; } // Supplied by the animation engine.
    public int AnimationEvent { get; set; } // Supplied by the animation engine.
    public int AnimationRelativeStep { get; set; } // Supplied by the animation engine.
    public bool OnScreen;
    public bool IsActive;

    public object? WarningEffect;
    public object? LinkedObject;
    public object? ExplosionEffect;
    public int[] CurrentAttackScript = Array.Empty<int>();
    public int AttackScriptIndex;

    public void Update(IColonelWorld world)
    {
        PreviousX = X;
        PreviousY = Y;
        switch (Lifecycle)
        {
            case ColonelLifecycle.Spawn:
                UpdateSpawn(world);
                break;
            case ColonelLifecycle.Active:
                UpdateActive(world);
                break;
            case ColonelLifecycle.Death:
                UpdateDeath(world);
                break;
        }
    }

    private void UpdateSpawn(IColonelWorld world)
    {
        if (SpawnSubState == 0)
        {
            Variant = world.SpawnVariant;
            if (Variant == 1)
            {
                SpawnSubState++;
            }
            else
            {
                WarningEffect = world.TrySpawnEffect(0x18, this);
                if (WarningEffect == null)
                    return;

                world.StartPlayerScriptAction(0x15, 0);
                SpawnSubState++;
            }
            return;
        }

        if (Variant == 0 && world.IsEffectActive(WarningEffect))
            return;

        Initialize(world);
    }

    private void Initialize(IColonelWorld world)
    {
        IntroRoute = Variant == 0 ? 0 : 1;
        BackgroundOffset = world.PlayerBackgroundOffset;
        XSpeed = 0;
        YSpeed = 0;
        XAcceleration = 0;
        Gravity = 0;
        AirState = 0;
        Facing = 0;
        Hp = 0;
        ContactDamage = 6;
        InvincibilityTimer = 0;
        IsActive = true;
        OnScreen = true;
        Animation = 0;
        CollisionFlashTimer = 0;
        CollisionFlashPhase = 0;
        world.ConfigureCollisionAndAnimation(this, Animations, CollisionBoxes);
        world.SetAnimation(this, 0); // Idle pose used before the port intro.
        world.SpawnAfterimages(this, count: 3);
        world.SetBoss(this);

        Behavior = ColonelBehavior.Intro;
        SubState = 0;
        IntroSubState = 0;
        Lifecycle = ColonelLifecycle.Active;
    }

    private void UpdateActive(IColonelWorld world)
    {
        RunBehavior(world);
        int collision = world.CheckHit(this);

        if (CollisionFlashTimer != 0)
        {
            if ((CollisionFlashTimer & 1) == 0)
                SpriteFlags |= 0x8000;
            else
                SpriteFlags &= 0x7FFF;

            if (--CollisionFlashTimer == 0)
            {
                world.SetDefaultCollision(this);
                CollisionFlashPhase = 0;
            }
        }
        else if (collision < 0)
        {
            Lifecycle = ColonelLifecycle.Death;
            DeathBranch = Variant == 0 ? ColonelDeathBranch.Defeat : ColonelDeathBranch.Retreat;
            DeathSubState = 0;
            SpriteFlags &= 0x7FFF;
            world.SetPlayerSpikeImmune(true);
            world.UpdateOnScreen(this);
            return;
        }
        else if (collision != 0 && collision != 0x7F)
        {
            world.SetHitCollision(this);
            CollisionFlashTimer = 0x40;
            CollisionFlashPhase = 1;
        }

        world.UpdateCollision(this);
    }

    private void RunBehavior(IColonelWorld world)
    {
        switch (Behavior)
        {
            case ColonelBehavior.HitReaction:
                world.RunEnemyHitReaction(this);
                break;
            case ColonelBehavior.StartFight:
                Behavior = ColonelBehavior.Guard;
                SubState = 0;
                IntroSubState = 0;
                break;
            case ColonelBehavior.Intro:
                if (IntroRoute == 0)
                    UpdatePortIntro(world);
                else
                    UpdateHallIntro(world);
                break;
            case ColonelBehavior.Guard:
                UpdateGuard(world);
                break;
            case ColonelBehavior.TeleportSlash:
                UpdateTeleportSlash(world);
                break;
            case ColonelBehavior.Dash:
                UpdateDash(world);
                break;
            case ColonelBehavior.SaberWaves:
                UpdateSaberWaves(world);
                break;
            case ColonelBehavior.FlashStrike:
                UpdateFlashStrike(world);
                break;
            case ColonelBehavior.JumpSlam:
                UpdateJumpSlam(world);
                break;
        }
    }

    private void UpdateDeath(IColonelWorld world)
    {
        if (DeathBranch == ColonelDeathBranch.Defeat)
            UpdateDefeat(world);
        else
            UpdateRetreat(world);
    }

    private void UpdateDefeat(IColonelWorld world)
    {
        switch (DeathSubState)
        {
            case 0:
                int dialogueFacing = X > world.PlayerX ? 1 : 0;
                FacePlayer(world);
                world.StartPlayerScriptAction(0x14, dialogueFacing << world.PlayerFacingShift);
                world.SetScreenFilter(0x25, 0x10);
                world.ClearScreenFilter();
                world.RequestPaletteLoad();
                if (AirState == 0)
                {
                    world.SetAnimation(this, 0x18); // Grounded defeat pose.
                    DeathSubState += 3;
                }
                else
                {
                    world.SetAnimation(this, 0xA); // Airborne defeat pose.
                    XSpeed = Facing != 0 ? Fixed(-3) : Fixed(3);
                    XAcceleration = 0;
                    YSpeed = 0;
                    Gravity = Fixed(0.2578125);
                    DeathSubState++;
                }
                world.UpdateOnScreen(this);
                break;
            case 1:
                world.MoveWithGravity(this);
                if ((world.CollisionFlags(this) & 8) != 0)
                {
                    world.PlaySound(this, 0xD1);
                    world.SetAnimation(this, 4); // Landing impact.
                    world.ShakeScreenY(0x18, 2, 1);
                    AirState = 0;
                    world.SetAnimation(this, 0x18); // Defeated on the ground.
                    DeathSubState++;
                    return;
                }
                if ((world.CollisionFlags(this) & 3) != 0)
                    XSpeed = 0;
                world.UpdateOnScreen(this);
                break;
            case 2:
                DeathSubState++;
                break;
            case 3:
                world.PlayDialogue(world.CurrentCharacter == 0 ? 0x33 : 0x2E,
                    world.CurrentCharacter == 0 ? 4 : 5, 0);
                DeathSubState++;
                world.UpdateOnScreen(this);
                break;
            case 4:
                if (world.DialogueFinished)
                {
                    Timer = 0x7F;
                    AnimationTimer = 0x19;
                    InvincibilityTimer = 0x19;
                    DeathSubState++;
                }
                world.UpdateOnScreen(this);
                break;
            case 5:
                UpdateDefeatBlink(world);
                break;
            case 6:
                OnScreen = false;
                if (world.IsEffectActive(ExplosionEffect))
                {
                    if (world.EffectSubState(ExplosionEffect) == 0)
                    {
                        if (AnimationTimer-- == 0)
                        {
                            SpriteFlags ^= 0x8000;
                            AnimationTimer = 5;
                        }
                        world.UpdateOnScreen(this);
                    }
                }
                else
                {
                    LinkedObject = null;
                    ExplosionEffect = null;
                    CurrentAttackScript = Array.Empty<int>();
                    AttackScriptIndex = 0;
                    world.EndPlayerScriptAction();
                    world.DisableBoss();
                    world.ClearObjectState(this);
                }
                break;
        }
    }

    private void UpdateDefeatBlink(IColonelWorld world)
    {
        if (--Timer == 0)
        {
            DeathSubState++;
            ExplosionEffect = world.TrySpawnEffect(0x1A, this);
        }

        world.UpdateOnScreen(this);
        if (AnimationTimer-- != 0)
            return;

        SpriteFlags ^= 0x8000;
        if ((InvincibilityTimer -= 5) > 0x19)
            InvincibilityTimer = 0;
        AnimationTimer = InvincibilityTimer > 5 ? InvincibilityTimer : 5;
    }

    private void UpdateRetreat(IColonelWorld world)
    {
        switch (DeathSubState)
        {
            case 0:
                world.StartPlayerScriptAction(0x15, 0);
                world.SetAnimation(this, 6);
                Timer = 0x20; // 32 updates before vanishing.
                XSpeed = 0;
                XAcceleration = Fixed(1);
                YSpeed = 0;
                Gravity = 0;
                world.DisableHurtAndAttackBoxes(this);
                DeathSubState++;
                world.PlaySound(this, 0xD3);
                world.UpdateOnScreen(this);
                break;
            case 1:
                RetreatVanish(world);
                break;
            case 2:
                if (Timer != 0)
                {
                    Timer--;
                    break;
                }
                if (world.PlayerScriptState == -1)
                {
                    world.SetX(this, world.BackgroundLeft + 0x100);
                    Timer = 0x20;
                    XSpeed = Fixed(32);
                    XAcceleration = Fixed(-1);
                    FacePlayer(world);
                    world.PlaySound(this, 0xD3);
                    DeathSubState++;
                }
                break;
            case 3:
                if (--Timer == 0)
                {
                    world.SetAnimation(this, 0x18); // Retreat dialogue pose.
                    FacePlayer(world);
                    world.PlayDialogue(0x23, 3, 0);
                    DeathSubState++;
                }
                else
                {
                    world.Animate(this);
                    RetreatShake(world);
                }
                world.UpdateOnScreen(this);
                break;
            case 4:
                if (world.DialogueFinished)
                    DeathSubState++;
                world.UpdateOnScreen(this);
                break;
            case 5:
                world.SetAnimation(this, 6);
                Timer = 0x20; // 32-update second vanish.
                XSpeed = 0;
                XAcceleration = Fixed(1);
                YSpeed = 0;
                Gravity = 0;
                world.DisableHurtAndAttackBoxes(this);
                DeathSubState++;
                world.PlaySound(this, 0xD3);
                world.UpdateOnScreen(this);
                break;
            case 6:
                RetreatVanish(world);
                break;
            case 7:
                if (--Timer == 0)
                {
                    world.EndPlayerScriptAction();
                    world.DisableBoss();
                    world.MarkStageBossFinished();
                }
                break;
        }
    }

    private void RetreatVanish(IColonelWorld world)
    {
        world.Animate(this);
        if (--Timer == 0)
        {
            OnScreen = false;
            Timer = 0x20;
            DeathSubState++;
        }
        else
        {
            XSpeed += XAcceleration;
            RetreatShake(world);
            world.UpdateOnScreen(this);
        }
    }

    private void RetreatShake(IColonelWorld world)
    {
        if (!world.ShakeEnabled)
            return;
        world.MoveXFixed(this, (world.BlinkClock(Timer) & 1) != 0 ? XSpeed : -XSpeed);
    }

    private void UpdatePortIntro(IColonelWorld world)
    {
        switch (IntroSubState)
        {
            case 0:
                LinkedObject = world.TrySpawnVisual(0x1E, 0, this, 0x10);
                if (LinkedObject != null)
                {
                    Timer = 0x10;
                    IntroSubState++;
                    world.PlaySound(this, 0xD7);
                }
                break;
            case 1:
                world.TickPortIntroFlash(this, ref IntroSubState);
                break;
            case 2:
                if (world.FlickerEnabled)
                    OnScreen = !OnScreen;
                if (OnScreen)
                    world.UpdateOnScreen(this);
                if (--Timer == 0)
                {
                    world.SetVisualVisible(LinkedObject);
                    world.EnableBoss();
                    IntroSubState++;
                }
                break;
            case 3:
                world.Animate(this);
                if (AnimationEvent == 1)
                    world.PlaySound(this, 0xD5);
                if (AnimationRelativeStep == 0)
                {
                    world.SetAnimation(this, 0); // Return to the port-intro idle pose.
                    world.PlayDialogue(world.CurrentCharacter == 0 ? 0x25 : 0x1E,
                        0xFF, world.CharacterState);
                    world.MarkCharacterDialogueShown();
                    IntroSubState++;
                }
                world.UpdateOnScreen(this);
                break;
            case 4:
                if (world.DialogueFinished)
                {
                    AnimationTimer = 3;
                    IntroSubState++;
                    world.PlayBossVoice(8);
                }
                world.UpdateOnScreen(this);
                break;
            case 5:
                FillHealth(world);
                break;
        }
        world.CollidePlayer(this);
    }

    private void UpdateHallIntro(IColonelWorld world)
    {
        switch (IntroSubState)
        {
            case 0:
                if (Math.Abs(world.PlayerX - X) <= 0xB0)
                {
                    world.StartPlayerScriptAction(0x14, world.PlayerFacingRight);
                    world.SetHallBackgroundBounds(0x2C0, 0x2A0);
                    Timer = 0x78; // 120 updates before the first portrait.
                    IntroSubState++;
                }
                break;
            case 1:
                if (--Timer == 0)
                {
                    LinkedObject = world.TrySpawnPortrait(this, playerPortrait: true);
                    if (LinkedObject != null)
                    {
                        Timer = 0x3C; // 60 updates before dialogue.
                        IntroSubState++;
                    }
                }
                break;
            case 2:
                if (--Timer == 0)
                {
                    world.PlayDialogue(0x22, 0xFF, world.CharacterState);
                    world.MarkCharacterDialogueShown();
                    IntroSubState++;
                }
                break;
            case 3:
                if (world.DialogueFinished)
                {
                    LinkedObject = world.TrySpawnPortrait(this, playerPortrait: false);
                    if (LinkedObject != null)
                    {
                        Timer = 0x3C; // 60 updates before Colonel's portrait.
                        IntroSubState++;
                    }
                }
                break;
            case 4:
                if (--Timer == 0)
                {
                    Timer = 0x30; // 48-update hall entrance delay.
                    world.SetAnimation(this, 2); // Standing pose before the blink-in.
                    IntroSubState++;
                }
                break;
            case 5:
                if (--Timer != 0)
                {
                    if (world.FlickerEnabled)
                        OnScreen = !OnScreen;
                    if (OnScreen)
                        world.UpdateOnScreen(this);
                }
                else
                {
                    world.SetAnimation(this, 1); // Hall introduction pose.
                    world.EnableBoss();
                    IntroSubState++;
                    world.PlayBossVoice(8);
                }
                break;
            case 6:
                world.Animate(this);
                if (AnimationRelativeStep == 0)
                {
                    world.SetAnimation(this, 2); // Standing pose during the flash.
                    AnimationTimer = 3;
                    IntroSubState++;
                    world.SetScreenFilter(2, 0xF);
                    if (world.TrySpawnEffect(3, this) != null)
                        Timer = 1;
                }
                world.UpdateOnScreen(this);
                break;
            case 7:
                world.Animate(this);
                if (--Timer == 0)
                {
                    world.TrySpawnEffect(2, this);
                    IntroSubState++;
                }
                break;
            case 8:
                world.Animate(this);
                FillHealth(world);
                break;
        }
        world.CollidePlayer(this);
    }

    private void FillHealth(IColonelWorld world)
    {
        if (world.UpdateBossMusicDelay() == 0)
        {
            if (--AnimationTimer == 0)
            {
                world.PlaySound(null, 0x0E);
                AnimationTimer = 3;
            }
            if (++Hp == 0x30)
            {
                PickAttackScript(world);
                Behavior = ColonelBehavior.Guard;
                SubState = 0;
                IntroSubState = 0;
                AnimationTimer = 0;
                world.EndPlayerScriptAction();
            }
        }
        world.UpdateOnScreen(this);
    }

    private void UpdateGuard(IColonelWorld world)
    {
        switch (SubState)
        {
            case 0:
                if (CurrentAttackScript.Length == 0 || AttackScriptIndex >= CurrentAttackScript.Length)
                    PickAttackScript(world);
                if (CurrentAttackScript[AttackScriptIndex] == 0xFF)
                    PickAttackScript(world);
                world.SetDefaultBoxes(this);
                world.SetDefaultCollision(this);
                CollisionFlashTimer = 0;
                int next = CurrentAttackScript[AttackScriptIndex++];
                if (next == 3)
                {
                    world.SetAnimation(this, 2); // Guard/watch pose.
                    Timer = 0x3C;
                    SubState++;
                }
                else
                {
                    Behavior = (ColonelBehavior)next;
                    SubState = 0;
                }
                break;
            case 1:
                world.Animate(this);
                if (--Timer <= 0)
                    SubState = 0;
                else if (world.IsShotIncoming(this))
                {
                    Timer = 0x10;
                    SubState++;
                }
                break;
            case 2:
                if (--Timer == 0)
                {
                    world.SetAnimation(this, 9); // Guard block.
                    world.SetHitCollision(this);
                    Timer = 0x3C;
                    SubState++;
                }
                break;
            case 3:
                world.Animate(this);
                if (--Timer == 0)
                {
                    world.SetDefaultCollision(this);
                    CollisionFlashTimer = 0;
                    SubState = 0;
                }
                break;
        }

        FacePlayer(world);
        world.UpdateOnScreen(this);
    }

    private void UpdateTeleportSlash(IColonelWorld world)
    {
        switch (SubState)
        {
            case 0:
                BeginVanish(world);
                SubState++;
                break;
            case 1:
                VanishShake(world, 0x28);
                break;
            case 2:
                if (--Timer == 0)
                {
                    world.SetX(this, world.PlayerX < world.BackgroundLeft + 0xB0
                        ? world.PlayerX + 0x30
                        : world.PlayerX - 0x30);
                    FacePlayer(world);
                    world.SetAnimation(this, 5); // Teleport slash.
                    world.PlaySound(this, 0xD4);
                    world.SetSlashBoxes(this);
                    Timer = 0x1E;
                    SubState++;
                }
                break;
            case 3:
                if (AnimationRelativeStep == 0)
                {
                    if (--Timer == 0)
                    {
                        world.SetSlashBoxes(this);
                        Behavior = ColonelBehavior.Guard;
                        SubState = 0;
                    }
                }
                else
                {
                    world.Animate(this);
                    if (AnimationEvent != 0)
                        world.TrySpawnColonelShot(this, 0x40);
                }
                world.UpdateOnScreen(this);
                break;
        }
    }

    private void BeginVanish(IColonelWorld world)
    {
        world.SetAnimation(this, 6); // Shared vanish animation.
        Timer = 0x20;
        XSpeed = 0;
        XAcceleration = Fixed(1);
        YSpeed = 0;
        Gravity = 0;
        world.DisableHurtAndAttackBoxes(this);
        world.PlaySound(this, 0xD3);
    }

    private void VanishShake(IColonelWorld world, int hiddenDelay)
    {
        world.Animate(this);
        if (--Timer == 0)
        {
            OnScreen = false;
            Timer = hiddenDelay;
            SubState++;
        }
        else
        {
            XSpeed += XAcceleration;
            if (world.ShakeEnabled)
                world.MoveXFixed(this, (world.BlinkClock(Timer) & 1) != 0 ? XSpeed : -XSpeed);
            world.UpdateOnScreen(this);
        }
    }

    private void UpdateDash(IColonelWorld world)
    {
        switch (SubState)
        {
            case 0:
                FaceCenter(world);
                XSpeed = 0;
                XAcceleration = Fixed(-0.1875);
                YSpeed = 0;
                Gravity = 0;
                Timer = 0x1E;
                world.DisableHurtAndAttackBoxes(this);
                world.SetDashCollisionFlag(this);
                world.SetAnimation(this, 6); // Dash start.
                world.PlaySound(this, 0xD2);
                SubState++;
                break;
            case 1:
                world.MoveWithGravity(this);
                if (Facing != 0)
                {
                    if (XSpeed < 0x42000)
                        XSpeed = 0x42000;
                    if (world.BackgroundLeft + 0x110 > X)
                        break;
                }
                else
                {
                    if (XSpeed > -0x42000)
                        XSpeed = -0x42000;
                    if (world.BackgroundLeft + 0x50 < X)
                        break;
                }
                XSpeed = Facing != 0 ? 0x42000 : -0x42000; // +/-4.125 pixels/update.
                XAcceleration = -0x3000; // -0.1875 pixels/update^2.
                world.SetDashCollisionFlag(this, false);
                world.SetAnimation(this, 2); // Dash braking pose.
                SubState++;
                break;
            case 2:
                world.Animate(this);
                world.MoveWithGravity(this);
                if (Facing != 0)
                {
                    if (XSpeed < 0)
                        XSpeed = 0;
                }
                else if (XSpeed > 0)
                    XSpeed = 0;

                if (XSpeed == 0)
                {
                    world.SetDefaultBoxes(this);
                    Behavior = ColonelBehavior.Guard;
                    SubState = 0;
                }
                break;
        }
        world.CollidePlayer(this);
        world.UpdateOnScreen(this);
    }

    private void UpdateSaberWaves(IColonelWorld world)
    {
        switch (SubState)
        {
            case 0:
                world.SetAnimation(this, 4); // Low-wave stance.
                world.PlaySound(this, 0xDA);
                world.SetSlashBoxes(this);
                WaveDelay = Variant == 0 ? 0x14 : 0x28;
                Timer = WaveDelay;
                SubState++;
                break;
            case 1:
            case 2:
            case 3:
                if (AnimationRelativeStep == 0)
                {
                    if (--Timer == 0)
                    {
                        if (SubState == 3)
                        {
                            world.SetDefaultBoxes(this);
                            world.SetAnimation(this, 0x17); // Recovery animation.
                            Timer = 0x28; // 40-count timer spans recovery and wait.
                        }
                        else
                        {
                            world.SetAnimation(this, SubState == 2 ? 4 : 5);
                            Timer = WaveDelay;
                        }
                        world.PlaySound(this, 0xDA);
                        SubState++;
                    }
                }
                else
                {
                    world.Animate(this);
                    if (AnimationEvent != 0)
                    {
                        int packedKind = SubState == 1 ? 0x00 : (SubState == 2 ? 0x01 : 0x00);
                        world.TrySpawnColonelShot(this, packedKind);
                    }
                }
                break;
            case 4:
                Timer--;
                if (AnimationRelativeStep == 0)
                {
                    world.SetAnimation(this, 2);
                    SubState++;
                }
                else
                    world.Animate(this);
                break;
            case 5:
                if (--Timer == 0)
                {
                    Behavior = ColonelBehavior.Guard;
                    SubState = 0;
                }
                else
                    world.Animate(this);
                break;
        }
        world.UpdateOnScreen(this);
    }

    private void UpdateFlashStrike(IColonelWorld world)
    {
        switch (SubState)
        {
            case 0:
                BeginVanish(world);
                SubState++;
                break;
            case 1:
                VanishShake(world, 0x28);
                break;
            case 2:
                if (--Timer == 0)
                {
                    world.SetX(this, world.BackgroundLeft + 0xA0);
                    Timer = 0x14;
                    XSpeed = Fixed(32);
                    XAcceleration = unchecked((int)0xFFFF0000); // -1 pixel/update squared.
                    world.PlaySound(this, 0xD3);
                    SubState++;
                }
                break;
            case 3:
                if (--Timer == 0)
                {
                    world.SetDefaultBoxes(this);
                    world.SetAnimation(this, 7); // Flash-strike attack.
                    SubState++;
                }
                else
                {
                    world.Animate(this);
                    XSpeed += XAcceleration;
                    if (world.ShakeEnabled)
                        world.MoveXFixed(this, (world.BlinkClock(Timer) & 1) != 0 ? XSpeed : -XSpeed);
                }
                world.UpdateOnScreen(this);
                break;
            case 4:
                if (AnimationEvent == 1)
                {
                    world.PlaySound(this, 0xD5);
                    LinkedObject = world.TrySpawnVisual(0x1E, 0, this, 0x30);
                    if (LinkedObject != null)
                        Timer = 0x30;
                    world.TrySpawnVisual(0x1E, 0x20, this, 0);
                    world.TrySpawnVisual(0x1E, 0x10, this, 0x50);
                    world.TrySpawnEffect(0x25, this);
                    SubState++;
                }
                else
                    world.Animate(this);
                world.UpdateOnScreen(this);
                break;
            case 5:
                if (--Timer == 0)
                {
                    world.SetVisualVisible(LinkedObject);
                    world.SetScreenFilter(0x25, 0x10);
                    world.ClearScreenFilter();
                    world.PlaySound(this, 0xD6);
                    SubState++;
                }
                world.UpdateOnScreen(this);
                break;
            case 6:
                if (AnimationRelativeStep == 0)
                {
                    world.TrySpawnColonelShot(this, 0x10);
                    world.PlaySound(this, 0xD7);
                    world.TrySpawnColonelShot(this, 0x11);
                    world.PlaySound(this, 0xD7);
                    world.TrySpawnVisual(0x1E, 0x30, this, 0);
                    world.ShakeScreenY(0x10, 2, 1);
                    Timer = 0x50;
                    SubState++;
                }
                else
                    world.Animate(this);
                world.UpdateOnScreen(this);
                break;
            case 7:
                if (--Timer == 0)
                {
                    world.SetAnimation(this, 8); // Flash-strike recovery.
                    SubState++;
                }
                world.UpdateOnScreen(this);
                break;
            case 8:
                world.Animate(this);
                if (AnimationRelativeStep == 0)
                {
                    world.SetAnimation(this, 2); // Return to guard.
                    Behavior = ColonelBehavior.Guard;
                    SubState = 0;
                }
                world.UpdateOnScreen(this);
                break;
        }
    }

    private void UpdateJumpSlam(IColonelWorld world)
    {
        switch (SubState)
        {
            case 0:
                XSpeed = 0;
                YSpeed = Fixed(6.5);
                XAcceleration = 0;
                Gravity = Fixed(0.2578125);
                world.SetAnimation(this, 3); // Jump.
                world.PlaySound(this, 0xD0);
                world.SetJumpSlamBoxes(this);
                SubState++;
                break;
            case 1:
                world.Animate(this);
                if (AnimationEvent == 1)
                    SubState++;
                break;
            case 2:
                world.Animate(this);
                if ((world.CollisionFlags(this) & 8) != 0)
                {
                    AirState = 1;
                    Timer = 0;
                    SubState++;
                }
                break;
            case 3:
                world.Animate(this);
                if (Timer == 0)
                    world.MoveWithGravity(this);
                else
                    Timer--;
                if (AirState == 1 && YSpeed < 0)
                {
                    AirState = -1;
                    Timer = 0x10;
                    world.PlaySound(this, 0xD8);
                }
                if (AirState == -1 && (world.CollisionFlags(this) & 8) != 0)
                {
                    world.PlaySound(this, 0xD1);
                    world.SetAnimation(this, 4); // Ground impact before shockwave.
                    world.ShakeScreenY(0x18, 2, 1);
                    AirState = 0;
                    SubState++;
                }
                break;
            case 4:
                world.Animate(this);
                if (AnimationEvent == 1)
                    world.PlaySound(this, 0xD5);
                if (AnimationRelativeStep == 0)
                {
                    world.TrySpawnColonelShot(this, 0x50, timer: 1);
                    world.PlaySound(this, 0xD9);
                    Timer = 0x50;
                    SubState++;
                }
                break;
            case 5:
                if (--Timer == 0)
                {
                    world.SetDefaultBoxes(this);
                    Behavior = ColonelBehavior.Guard;
                    SubState = 0;
                }
                break;
        }
        world.CollidePlayer(this);
        world.UpdateOnScreen(this);
    }

    private void PickAttackScript(IColonelWorld world)
    {
        int roll = world.Random() & 0xF;
        if (Variant == 1)
        {
            CurrentAttackScript = roll < 10
                ? new[] { 3, 6, 4, 5, 0xFF }
                : new[] { 3, 4, 4, 5, 0xFF };
        }
        else
        {
            int hpBand = (Hp - 1) / 24;
            CurrentAttackScript = hpBand == 0
                ? (roll < 7
                    ? new[] { 3, 6, 7, 5, 8, 0xFF }
                    : new[] { 3, 4, 4, 5, 7, 5, 0xFF })
                : (roll < 9
                    ? new[] { 3, 6, 4, 5, 7, 5, 0xFF }
                    : new[] { 3, 6, 4, 5, 0xFF });
        }
        AttackScriptIndex = 0;
    }

    private void FacePlayer(IColonelWorld world)
    {
        Facing = X > world.PlayerX ? 0 : world.PlayerFacingRight;
    }

    private void FaceCenter(IColonelWorld world)
    {
        Facing = X < world.BackgroundLeft + 0xB0 ? world.PlayerFacingRight : 0;
    }

    private static int Fixed(double value) => (int)(value * 0x10000);

    // Raw source animation-step tuples: (duration, flags, relative step, frame).
    // Tables 0-24 correspond to D_80104770; several are defined but unused here.
    private static readonly AnimationStep[][] Animations =
    {
        new[] { new AnimationStep(24, 0, 0, 0x00) }, // 0: idle / port intro.
        new[] { new AnimationStep(2, 0, 1, 1), new AnimationStep(10, 0, 1, 2), new AnimationStep(2, 0, 1, 3), new AnimationStep(2, 0, 1, 4), new AnimationStep(4, 0, 1, 5), new AnimationStep(4, 0, 1, 6), new AnimationStep(4, 0, 1, 7), new AnimationStep(4, 0, 1, 8), new AnimationStep(6, 0, 1, 9), new AnimationStep(3, 0, 1, 10), new AnimationStep(2, 0, 0, 11) }, // 1: hall intro.
        new[] { new AnimationStep(1, 0, 1, 12), new AnimationStep(1, 0, 1, 13), new AnimationStep(1, 0, -2, 14) }, // 2: standing/guard/recovery.
        new[] { new AnimationStep(3, 0, 1, 15), new AnimationStep(5, 0, 1, 16), new AnimationStep(1, 1, 1, 16), new AnimationStep(1, 0, 1, 17), new AnimationStep(1, 0, 1, 18), new AnimationStep(1, 0, -2, 19) }, // 3: jump.
        new[] { new AnimationStep(6, 0, 1, 20), new AnimationStep(2, 0, 1, 21), new AnimationStep(2, 0, 1, 22), new AnimationStep(1, 1, 1, 23), new AnimationStep(2, 0, 1, 24), new AnimationStep(4, 0, 0, 25) }, // 4: saber waves.
        new[] { new AnimationStep(6, 0, 1, 26), new AnimationStep(2, 0, 1, 27), new AnimationStep(2, 0, 1, 28), new AnimationStep(1, 1, 1, 29), new AnimationStep(2, 0, 1, 30), new AnimationStep(3, 0, 1, 31), new AnimationStep(1, 0, 0, 31) }, // 5: slash.
        new[] { new AnimationStep(4, 0, 1, 32), new AnimationStep(2, 0, 1, 33), new AnimationStep(2, 0, 1, 34), new AnimationStep(2, 0, -3, 35) }, // 6: vanish/dash start.
        new[] { new AnimationStep(2, 0, 1, 36), new AnimationStep(10, 0, 1, 37), new AnimationStep(2, 0, 1, 38), new AnimationStep(2, 0, 1, 39), new AnimationStep(3, 0, 1, 40), new AnimationStep(1, 1, 1, 40), new AnimationStep(4, 0, 1, 41), new AnimationStep(4, 0, 1, 42), new AnimationStep(4, 0, 1, 43), new AnimationStep(6, 0, 1, 44), new AnimationStep(3, 0, 1, 45), new AnimationStep(2, 0, 1, 46), new AnimationStep(3, 0, 1, 47), new AnimationStep(12, 0, 1, 48), new AnimationStep(2, 0, 1, 49), new AnimationStep(2, 0, 1, 50), new AnimationStep(8, 0, 0, 51) }, // 7: flash-strike.
        new[] { new AnimationStep(3, 0, 1, 47), new AnimationStep(12, 0, 0, 48) }, // 8: flash-strike recovery.
        new[] { new AnimationStep(2, 0, 1, 52), new AnimationStep(12, 0, 0, 53) }, // 9: guard block.
        new[] { new AnimationStep(24, 0, 0, 54) }, // 10: airborne defeat.
        new[] { new AnimationStep(2, 0, 1, 61), new AnimationStep(1, 1, 1, 62), new AnimationStep(1, 0, 1, 62), new AnimationStep(2, 0, 1, 55), new AnimationStep(2, 0, 1, 56), new AnimationStep(2, 0, 1, 55), new AnimationStep(2, 0, 1, 62), new AnimationStep(2, 0, 0, 61) }, // 11: defined, not selected.
        new[] { new AnimationStep(2, 0, 1, 61), new AnimationStep(2, 0, 1, 62), new AnimationStep(1, 1, 1, 55), new AnimationStep(1, 0, 1, 55), new AnimationStep(2, 0, 1, 56), new AnimationStep(2, 0, 1, 57), new AnimationStep(2, 0, 1, 56), new AnimationStep(2, 0, 1, 55), new AnimationStep(2, 0, 1, 62), new AnimationStep(2, 0, 0, 61) }, // 12: defined, not selected.
        new[] { new AnimationStep(2, 0, 1, 61), new AnimationStep(2, 0, 1, 62), new AnimationStep(2, 0, 1, 55), new AnimationStep(1, 1, 1, 56), new AnimationStep(1, 0, 1, 56), new AnimationStep(2, 0, 1, 57), new AnimationStep(2, 0, 1, 58), new AnimationStep(2, 0, 1, 59), new AnimationStep(2, 0, 1, 60), new AnimationStep(2, 0, 1, 59), new AnimationStep(2, 0, 1, 58), new AnimationStep(2, 0, 1, 57), new AnimationStep(2, 0, 1, 56), new AnimationStep(2, 0, 1, 55), new AnimationStep(2, 0, 1, 62), new AnimationStep(2, 0, 0, 61) }, // 13: defined, not selected.
        new[] { new AnimationStep(2, 0, 1, 64), new AnimationStep(2, 0, 1, 65), new AnimationStep(2, 0, -2, 66) }, // 14: defined, not selected.
        new[] { new AnimationStep(1, 0, 1, 67), new AnimationStep(1, 0, 1, 68), new AnimationStep(1, 0, 1, 69), new AnimationStep(1, 0, -3, 70) }, // 15: defined, not selected.
        new[] { new AnimationStep(1, 0, 1, 71), new AnimationStep(1, 0, 1, 72), new AnimationStep(1, 0, 1, 73), new AnimationStep(1, 0, -3, 74) }, // 16: defined, not selected.
        new[] { new AnimationStep(1, 0, 1, 75), new AnimationStep(1, 0, 1, 76), new AnimationStep(1, 0, 1, 77), new AnimationStep(1, 0, 1, 78), new AnimationStep(1, 0, 1, 79), new AnimationStep(1, 0, 1, 80), new AnimationStep(1, 0, 1, 81), new AnimationStep(1, 0, -7, 82) }, // 17: defined, not selected.
        new[] { new AnimationStep(1, 0, 1, 83), new AnimationStep(1, 0, 1, 84), new AnimationStep(1, 0, -2, 85) }, // 18: defined, not selected.
        new[] { new AnimationStep(2, 0, 1, 86), new AnimationStep(3, 0, -1, 87) }, // 19: defined, not selected.
        new[] { new AnimationStep(1, 0, 1, 88), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 89), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 90), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 91), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 92), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 93), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 94), new AnimationStep(1, 0, 1, 100), new AnimationStep(1, 0, 1, 95), new AnimationStep(1, 0, -15, 100) }, // 20: defined, not selected.
        new[] { new AnimationStep(1, 0, 1, 96), new AnimationStep(1, 0, 1, 97), new AnimationStep(2, 0, 1, 98), new AnimationStep(3, 0, -3, 99) }, // 21: defined, not selected.
        new[] { new AnimationStep(2, 0, 1, 4), new AnimationStep(4, 0, 1, 5), new AnimationStep(3, 0, 1, 6), new AnimationStep(1, 1, 1, 6), new AnimationStep(4, 0, 1, 7), new AnimationStep(4, 0, 1, 8), new AnimationStep(8, 0, 1, 9), new AnimationStep(6, 0, 1, 10), new AnimationStep(5, 0, 1, 11), new AnimationStep(1, 0, 0, 11) }, // 22: defined, not selected.
        new[] { new AnimationStep(2, 0, 1, 4), new AnimationStep(4, 0, 1, 5), new AnimationStep(3, 0, 1, 6), new AnimationStep(1, 1, 1, 6), new AnimationStep(4, 0, 1, 7), new AnimationStep(4, 0, 1, 8), new AnimationStep(8, 0, 1, 9), new AnimationStep(6, 0, 1, 10), new AnimationStep(5, 0, 1, 11), new AnimationStep(1, 0, 0, 11) }, // 22: port flash (source index 0x16).
        new[] { new AnimationStep(3, 0, 1, 15), new AnimationStep(6, 0, 0, 16) }, // 23: saber-wave recovery (source index 0x17).
        new[] { new AnimationStep(3, 0, 0, 0x65) } // 24: defeat/fall (source index 0x18).
    };

    private static readonly int[][] CollisionBoxes =
    {
        new[] { -1, -2, 16, 30 }, // Initial terrain box.
        new[] { -12, -38, 28, 66 }, // Default hurt box.
        new[] { -4, -30, 14, 58 }, // Default attack box.
        new[] { -22, -13, 40, 43 }, // Slash attack box.
        new[] { -29, -22, 47, 52 }, // Slash hurt box.
        new[] { -22, -13, 40, 43 }, // Jump-slam attack box.
        new[] { -29, -22, 47, 52 } // Jump-slam hurt box.
    };
}

internal readonly record struct AnimationStep(int Duration, int Flags, int RelativeStep, int Frame);

internal interface IColonelWorld
{
    int SpawnVariant { get; }
    int PlayerBackgroundOffset { get; }
    int PlayerX { get; }
    int PlayerFacingRight { get; }
    int PlayerFacingShift { get; }
    int CurrentCharacter { get; }
    int CharacterState { get; }
    int PlayerScriptState { get; }
    int BackgroundLeft { get; }
    bool DialogueFinished { get; }
    bool FlickerEnabled { get; }
    bool ShakeEnabled { get; }

    void ConfigureCollisionAndAnimation(Colonel colonel, AnimationStep[][] animations, int[][] collisionBoxes);
    void SetAnimation(Colonel colonel, int animation);
    void Animate(Colonel colonel);
    void UpdateCollision(Colonel colonel);
    int CheckHit(Colonel colonel);
    int CollisionFlags(Colonel colonel);
    void SetDefaultCollision(Colonel colonel);
    void SetHitCollision(Colonel colonel);
    void SetDefaultBoxes(Colonel colonel);
    void SetSlashBoxes(Colonel colonel);
    void SetJumpSlamBoxes(Colonel colonel);
    void DisableHurtAndAttackBoxes(Colonel colonel);
    void UpdateOnScreen(Colonel colonel);
    void CollidePlayer(Colonel colonel);
    void MoveWithGravity(Colonel colonel);
    void SetDashCollisionFlag(Colonel colonel, bool enabled = true);
    void SetPlayerSpikeImmune(bool enabled);
    void StartPlayerScriptAction(int action, int facing);
    void EndPlayerScriptAction();
    void SetBoss(Colonel colonel);
    void EnableBoss();
    void DisableBoss();
    void MarkStageBossFinished();
    void ClearObjectState(Colonel colonel);
    void RunEnemyHitReaction(Colonel colonel);
    void SpawnAfterimages(Colonel colonel, int count);
    object? TrySpawnEffect(int id, Colonel owner);
    object? TrySpawnVisual(int id, int subId, Colonel owner, int duration);
    object? TrySpawnPortrait(Colonel owner, bool playerPortrait);
    bool IsEffectActive(object? effect);
    int EffectSubState(object? effect);
    void SetVisualVisible(object? visual);
    void PlaySound(Colonel? owner, int soundId);
    void PlayBossVoice(int voiceId);
    void PlayDialogue(int dialogueId, int portrait, int characterState);
    void MarkCharacterDialogueShown();
    void SetScreenFilter(int effect, int amount);
    void ClearScreenFilter();
    void RequestPaletteLoad();
    void ShakeScreenY(int duration, int intensity, int mode);
    int UpdateBossMusicDelay();
    bool IsShotIncoming(Colonel colonel);
    int BlinkClock(int timer);
    void SetX(Colonel colonel, int pixelX);
    void MoveXFixed(Colonel colonel, int fixedDelta);
    int Random();
    void SetHallBackgroundBounds(int first, int second);
    void TickPortIntroFlash(Colonel colonel, ref int subState);
    void TrySpawnColonelShot(Colonel owner, int packedKind, int timer = 0);
}
