using System;
using System.Collections;
using System.Linq;
using GlobalEnums;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Gifts of the players of a checked save to each other (the user, 01-02): a consumable, as the first page of the
/// inventory sorts them (CollectableItem.IsConsumable), that is gone once it is used names the button that gives it
/// away under its description. Pressed, the inventory closes, and the local player has one of it in hand and walks.
/// Beside another player, the button that strikes shows over the head of that one, and hands it to them by the move
/// that the hero puts the things of a wish into the box of a board with. The next one is in hand then, for as long as
/// there are any left. Whatever else the player does, a jump, a dash, a talk, and a blow or another room too, puts it
/// back into the bag.
///
/// The thing is out of the bag here as it is handed over, and goes into that of the other in their own game, by the way
/// that the game has one picked up. One that they can hold no more of comes back.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What the word of a gift is (<see cref="CoopSaveUpdate.Part"/>): what the sender's player has in hand, one handed
    /// to the player it is for, and one that the sender's player had no room for.
    /// </summary>
    private const ushort GiftInHandPart = 0, GiftHandedPart = 1, GiftRefusedPart = 2;

    /// <summary>
    /// The moves with which the hero reaches out to the box of a board and back, and how long she stays so between them
    /// (the state machine 'Hand In Sequence' of the boards).
    /// </summary>
    private const string GiftOutClipName = "Collect Stand 1", GiftBackClipName = "Collect Stand 3";

    /// <inheritdoc cref="GiftOutClipName"/>
    private const float GiftOutTime = 0.2f;

    /// <summary>
    /// How far to the side another player may be to be handed something, as far as the game has most people talked to
    /// from, and how far up or down, which leaves out one on a ledge above.
    /// </summary>
    private static readonly Vector2 GiftReach = new(3f, 1f);

    /// <summary>
    /// The hold on the local player while they hand something over.
    /// </summary>
    private readonly HeroHold _giftHold = new(false);

    /// <summary>
    /// What the local player took out of the bag to give away, or null.
    /// </summary>
    private CollectableItem? _gift;

    /// <summary>
    /// Whether they have it in hand, which they do once they are free: off the bench that they took it out on.
    /// </summary>
    private bool _isGiftInHand;

    /// <summary>
    /// The move in which they hand it over, while they do.
    /// </summary>
    private Coroutine? _givingGift;

    /// <summary>
    /// Whether the room has the local player walk now, whatever they have in hand.
    /// </summary>
    private bool _roomHasHeroWalk;

    /// <summary>
    /// The button in the line under the description of a consumable, of which the one over a head is a copy.
    /// </summary>
    private ActionButtonIcon? _giftLineButton;

    /// <summary>
    /// The button over the head of the player whom the thing in hand would go to.
    /// </summary>
    private GameObject? _giftButton;

    /// <summary>
    /// Registers the hooks on the inventory, where things are taken out to give away, and on what the hero does with
    /// one in hand.
    /// </summary>
    private void RegisterGiftHooks() {
        _hooks.Add(
            typeof(InventoryItemCollectable).GetMethod("DisplayPromptData", InstanceFlags),
            new Action<Action<InventoryItemCollectable>, InventoryItemCollectable>((orig, self) => {
                orig(self);
                ShowGiftLine(self);
            })
        );
        _hooks.Add(
            typeof(InventoryItemSelectable).GetMethod(nameof(InventoryItemSelectable.Extra)),
            new Func<Func<InventoryItemSelectable, bool>, InventoryItemSelectable, bool>((orig, self) =>
                self is InventoryItemCollectable cell && TakeOutGift(cell) || orig(self)
            )
        );

        // Neither a strike nor a tool nor the start of a charged strike by the button that hands the thing over
        foreach (var name in new[] { "CanAttackAction", "CanNailCharge" }) {
            _hooks.Add(
                typeof(HeroController).GetMethod(name, InstanceFlags),
                new Func<Func<HeroController, bool>, HeroController, bool>((orig, self) =>
                    !_isGiftInHand && orig(self)
                )
            );
        }

        _hooks.Add(
            typeof(HeroController).GetMethod(nameof(HeroController.SetWalkZone)),
            new Action<Action<HeroController, bool>, HeroController, bool>((orig, self, isIn) => {
                _roomHasHeroWalk = isIn;
                orig(self, isIn || _isGiftInHand);
            })
        );
    }

    /// <summary>
    /// Whether the thing in a cell of the inventory is one that can be given away in the save as it is.
    /// </summary>
    private bool IsGiveable(InventoryItemCollectable cell) {
        return _checkedMembers.Count > 0 && LocalKnight.Body == null &&
               cell.Item.IsConsumable() && cell.Item.TakeItemOnConsume;
    }

    /// <summary>
    /// Whether anyone is there to give something to, and the bag is the local player's own, not the one that they are
    /// left with in the prison.
    /// </summary>
    private bool CanGiveNow() => IsMemberInRoom() && !CollectableItemManager.IsInHiddenMode();

    /// <summary>
    /// Names the button that gives the consumable away under its description, greyed out while nobody is there to give
    /// it to.
    /// </summary>
    private void ShowGiftLine(InventoryItemCollectable cell) {
        var lines = cell.buttonPromptDisplay;
        if (lines == null || !IsGiveable(cell)) {
            return;
        }

        // The press is that of MenuActions.Extra, which has no key of its own on a keyboard and takes the one of the dash
        // (Platform.GetMenuAction)
        var button = Platform.Current.WasLastInputKeyboard ? HeroActionButton.DASH : HeroActionButton.MENU_EXTRA;
        lines.Append(new InventoryItemButtonPromptData { Action = button, IsMenuButton = true }, !CanGiveNow(), 1);
        var line = (InventoryItemButtonPromptDisplay) lines.activeDisplays[^1];
        line.responseText.text = Lang.Pick("Give away", "赠送");
        _giftLineButton = line.icon;
    }

    /// <summary>
    /// Takes one of a consumable out of the bag to give away, and closes the inventory, or shakes it as the game does
    /// with what can't be used now.
    /// </summary>
    /// <returns>Whether the press was for that.</returns>
    private bool TakeOutGift(InventoryItemCollectable cell) {
        if (!IsGiveable(cell)) {
            return false;
        }

        if (!CanGiveNow()) {
            cell.failedAnimator.Play(cell.failedAnimId);
            cell.failedAudioTable.SpawnAndPlayOneShot(
                GlobalSettings.Audio.DefaultUIAudioSourcePrefab, cell.transform.position
            );
            return true;
        }

        PutGiftBack("they took out something else");
        _gift = cell.Item;
        EventRegister.SendEvent(EventRegisterEvents.InventoryCancel);
        Logger.Info($"[Gifts] The local player takes out '{_gift.name}', of {_gift.CollectedAmount}, to give away");
        return true;
    }

    /// <summary>
    /// Takes the thing in hand once the local player is free, shows whom it would go to, and hands it over at their
    /// press, or puts it back.
    /// </summary>
    private void UpdateGift() {
        if (_gift == null || _givingGift != null) {
            return;
        }

        var hero = HeroController.instance;
        if (!_isGiftInHand) {
            if (!CanGiveNow()) {
                PutGiftBack("nobody is there");
            } else if (!hero.controlReqlinquished && hero.CanInput() && hero.cState.onGround) {
                _isGiftInHand = true;
                hero.SetWalkZone(_roomHasHeroWalk);
                ShowGiftInHand(_gift);
            }

            return;
        }

        if (WhatTakesGift(hero) is { } what) {
            PutGiftBack(what);
            return;
        }

        var taker = TakerBeside(hero);
        ShowGiftButton(Ui.PhotoMode.IsOn ? null : taker);
        if (taker != null && hero.CanInput() && !hero.IsInputBlocked() &&
            InputHandler.Instance.inputActions.Attack.WasPressed) {
            ShowGiftButton(null);
            _givingGift = MonoBehaviourUtil.Instance.StartCoroutine(GiveGift(hero, taker));
        }
    }

    /// <summary>
    /// What has the local player put the thing in hand back into the bag, or null while they go on with it.
    /// </summary>
    private string? WhatTakesGift(HeroController hero) {
        var state = hero.cState;
        return !CanGiveNow() ? "nobody is there any more"
            : _gift!.CollectedAmount == 0 ? "there is none left"
            : state.recoiling || state.recoilFrozen ? "they were hurt"
            : hero.controlReqlinquished || HeroHold.IsTakenByGame(hero) ? "something else has them"
            : state.jumping || state.doubleJumping || state.wallSliding ? "they jumped"
            : state.dashing || state.backDashing ? "they dashed"
            : null;
    }

    /// <summary>
    /// Puts what the local player took out to give away back into the bag, which it never left.
    /// </summary>
    private void PutGiftBack(string why) {
        if (_gift == null) {
            return;
        }

        Logger.Info($"[Gifts] The local player puts '{_gift.name}' back: {why}");
        _gift = null;
        ShowGiftButton(null);
        if (!_isGiftInHand) {
            return;
        }

        _isGiftInHand = false;
        if (HeroController.SilentInstance is { } hero) {
            hero.SetWalkZone(_roomHasHeroWalk);
            ShowGiftInHand(null);
        }
    }

    /// <summary>
    /// Puts back what the local player took out to give away as they leave the save, also out of the move in which they
    /// hand it over.
    /// </summary>
    private void ResetGifts() {
        if (_givingGift != null) {
            MonoBehaviourUtil.Instance.StopCoroutine(_givingGift);
            _givingGift = null;
            _giftHold.LetGo();
        }

        PutGiftBack("they leave the save");
    }

    /// <summary>
    /// The player whom the thing in hand would go to: the nearest in reach who stands on their feet.
    /// </summary>
    private ClientPlayerData? TakerBeside(HeroController hero) {
        Vector2 Away(ClientPlayerData member) =>
            member.PlayerObject!.transform.position - hero.transform.position;

        return GetCheckedMembers().Where(member =>
            member.IsInLocalScene && member.PlayerObject != null &&
            !PlayerTargetRegistry.IsPlayerDown(member.PlayerObject) &&
            Mathf.Abs(Away(member).x) <= GiftReach.x && Mathf.Abs(Away(member).y) <= GiftReach.y
        ).OrderBy(member => Away(member).sqrMagnitude).FirstOrDefault();
    }

    /// <summary>
    /// Shows the button that strikes over the head of a player, or over no one's.
    /// </summary>
    private void ShowGiftButton(ClientPlayerData? taker) {
        var head = taker?.PlayerContainer != null ? taker.PlayerContainer.transform : null;
        if (_giftButton != null && _giftButton.transform.parent == head) {
            return;
        }

        if (_giftButton != null) {
            UnityEngine.Object.Destroy(_giftButton);
            _giftButton = null;
        }

        if (head != null && _giftLineButton != null) {
            _giftButton = GiftLooks.ShowButton(_giftLineButton, head);
        }
    }

    /// <summary>
    /// Has the local player hand over the thing in hand, turned to whom it goes to, by the move with which the hero
    /// puts something into the box of a board, and has the next in hand after it, if there is one. A blow before it is
    /// out of their hand ends it, and the thing stays.
    /// </summary>
    private IEnumerator GiveGift(HeroController hero, ClientPlayerData taker) {
        _giftHold.Take(hero);
        if (taker.PlayerObject!.transform.position.x > hero.transform.position.x) {
            hero.FaceRight();
        } else {
            hero.FaceLeft();
        }

        var control = hero.StopAnimationControlVersioned();
        yield return PlayThrough(GiftOutClipName);
        if (_giftHold.Held) {
            var gift = _gift!;
            gift.Take(1, false);
            SendGift(taker.Id, GiftHandedPart, gift);
            ShowGiftInHand(null);
            Logger.Info(
                $"[Gifts] The local player hands '{gift.name}' to {taker.Username}, {gift.CollectedAmount} left"
            );
            yield return new WaitForSeconds(GiftOutTime);
            yield return PlayThrough(GiftBackClipName);
            if (gift.CollectedAmount > 0) {
                ShowGiftInHand(gift);
            }
        }

        hero.StartAnimationControl(control);
        _giftHold.LetGo();
        _givingGift = null;

        IEnumerator PlayThrough(string clipName) {
            var clip = hero.AnimCtrl.GetClip(clipName);
            hero.AnimCtrl.animator.PlayFromFrame(clip, 0);
            for (var left = clip.Duration; left > 0f && _giftHold.Held; left -= Time.deltaTime) {
                yield return null;
            }
        }
    }

    /// <summary>
    /// Shows a thing in the hand of the local player, or nothing, in every game in the room.
    /// </summary>
    private void ShowGiftInHand(CollectableItem? gift) {
        GiftLooks.ShowInHand(HeroController.instance.gameObject, gift);
        SendToRoomMembers(GiftWord(GiftInHandPart, gift));
    }

    /// <summary>
    /// Tells a member who comes into the room what the local player has in hand to give away.
    /// </summary>
    private void SendGiftInHandTo(ClientPlayerData member) {
        if (_isGiftInHand) {
            SendGift(member.Id, GiftInHandPart, _gift!);
        }
    }

    private void SendGift(ushort id, ushort part, CollectableItem gift) {
        var word = GiftWord(part, gift);
        word.TargetId = id;
        Send(word);
    }

    private static CoopSaveUpdate GiftWord(ushort part, CollectableItem? gift) => new() {
        Kind = CoopSaveUpdateKind.Gift,
        Part = part,
        Names = gift == null ? [] : [gift.name]
    };

    /// <summary>
    /// Shows what another player has in hand to give away, puts what they hand over into the bag of the local player,
    /// with the game's own word of it, or that there is no room for more, and has the local player keep one that they
    /// had no room for.
    /// </summary>
    private void OnGift(ClientPlayerData player, CoopSaveUpdate update) {
        if (!IsFromMemberInSave(player)) {
            return;
        }

        var gift = update.Names is [var name] ? CollectableItemManager.GetItemByName(name) : null;
        if (update.Part == GiftInHandPart) {
            if (player.PlayerObject != null) {
                GiftLooks.ShowInHand(player.PlayerObject, gift);
            }

            return;
        }

        if (update.Part == GiftRefusedPart) {
            gift!.Collect(1, false);
            Chat(Lang.Pick(
                $"{player.Username} can hold no more of these, so you keep it.",
                $"{player.Username} 装不下了，东西还在你这里。"
            ));
            return;
        }

        var before = gift!.CollectedAmount;
        gift.Collect();
        Logger.Info(
            $"[Gifts] {player.Username} hands the local player '{gift.name}', of which they had {before} and have " +
            $"{gift.CollectedAmount} now"
        );
        if (gift.CollectedAmount == before) {
            SendGift(player.Id, GiftRefusedPart, gift);
        }
    }
}
