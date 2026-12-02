using System;
using System.Linq;
using System.Reflection;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private static readonly Func<ShopItemStats, bool>? ShopHasMaterials =
        (Func<ShopItemStats, bool>?) typeof(ShopItemStats).GetMethod("HasRequiredItems", InstanceFlags)
            ?.CreateDelegate(typeof(Func<ShopItemStats, bool>));
    private static readonly Func<SimpleShopMenu, ISimpleShopItem?>? SelectedSimpleShopItem =
        (Func<SimpleShopMenu, ISimpleShopItem?>?) typeof(SimpleShopMenu).GetMethod("GetCurrentSelectedItem", InstanceFlags)
            ?.CreateDelegate(typeof(Func<SimpleShopMenu, ISimpleShopItem>));
    private static readonly FieldInfo? SimpleShopState = typeof(SimpleShopMenu).GetField("state", InstanceFlags);

    private PlayMakerFSM? _loanItemList;
    private PlayMakerFSM? _loanShopWindow;
    private ShopMenuStock? _loanShopStock;
    private SimpleShopMenu? _simpleLoanShop;
    private object? _loanOfferItem;

    private void RegisterShopLoanEntry() {
        _uiManager.ShopLoanShortage = GetShopLoanShortage;
        _uiManager.ShopLoanContextValid = () =>
            _loanOfferItem != null && ReferenceEquals(_loanOfferItem, SelectedLoanItem(out _));
        AddWishTalkHook(typeof(ShopMenuStock).GetMethod(nameof(ShopMenuStock.BuildItemList), InstanceFlags),
            new Action<Action<ShopMenuStock>, ShopMenuStock>((orig, stock) => {
                orig(stock);
                var list = stock.GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == "Item List Control");
                if (list == null) {
                    return;
                }
                _loanItemList = list;
                _loanShopStock = stock;
                var window = list.FsmVariables.FindFsmGameObject("Parent")?.Value;
                _loanShopWindow = window != null ? FindShopFsm(window) : null;
            }));
        AddWishTalkHook(typeof(SimpleShopMenu).GetMethod("OnPaneStart", InstanceFlags),
            new Action<Action<SimpleShopMenu>, SimpleShopMenu>((orig, shop) => {
                orig(shop);
                _simpleLoanShop = shop;
            }));
    }

    private int GetShopLoanShortage() {
        _loanOfferItem = SelectedLoanItem(out var cost);
        return _loanOfferItem != null ? System.Math.Max(0, cost - PlayerData.instance.geo) : 0;
    }

    private object? SelectedLoanItem(out int cost) {
        cost = 0;
        if (_checkedMembers.Count == 0 || PlayerData.instance == null) {
            return null;
        }

        if (_simpleLoanShop != null && _simpleLoanShop.isActiveAndEnabled &&
            SimpleShopState?.GetValue(_simpleLoanShop) is Enum simpleState && Convert.ToInt32(simpleState) == 0 &&
            SelectedSimpleShopItem?.Invoke(_simpleLoanShop) is { } simpleItem) {
            cost = simpleItem.GetCost();
            return simpleItem;
        }

        if (_loanItemList == null || !_loanItemList.isActiveAndEnabled || _loanItemList.ActiveStateName != "Idle" ||
            _loanShopWindow == null || _loanShopWindow.ActiveStateName != "Open" || _loanShopStock == null ||
            _loanItemList.FsmVariables.FindFsmInt(ShopCurrentItemVariable) is not { } index ||
            index.Value < 0 || index.Value >= _loanShopStock.GetItemCount()) {
            return null;
        }

        var selected = _loanShopStock.GetItemGameObject(index.Value);
        if (selected == null || !selected.TryGetComponent<ShopItemStats>(out var stats) ||
            stats.Item == null || stats.Item.CurrencyType != CurrencyType.Money ||
            !stats.IsAvailable() || stats.IsAtMax() || ShopHasMaterials?.Invoke(stats) != true) {
            return null;
        }

        cost = stats.Item.Cost;
        return stats.Item;
    }
}
