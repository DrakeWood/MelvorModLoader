using CheatMenu;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GamesByMalcs.Melvor2.Data.Items;

namespace ActionQueue;

/// <summary>0.22.0: gold of the queue (footer) and the "Best income" page.</summary>
public sealed partial class QueueWindow
{
    const int IncomeRows = 60;

    void PaintNet()
    {
        try
        {
            (double net, int counted, int unknown) = Queue.NetOfQueue();
            if (counted == 0) { _net.Text = _net.TooltipText = ""; return; }
            _net.Text = Lang.F("window.net_queue", "Still to come: {net} gold", ("net", Money.Gp(net)));
            _net.TooltipText = Lang.F("window.net_queue_tip", "What the steps still to do add to the bank's worth, at the bank's sell prices now: what they make less what they use up and pay. {counted} step(s) counted; {unknown} could not be valued (fights, levels, a second goal...).\nSelling does not change it: it only turns items into gold.", ("counted", counted), ("unknown", unknown));
        }
        catch (Exception e) { Queue.Log("Money: the queue could not be valued: " + e.Message); }
    }

    void BuildIncomeForm(VBoxContainer form)
    {
        _incomeForm.AddThemeConstantOverride("separation", 8);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        Label hint = Style.Label(Lang.T("window.income.hint", "Gold per hour of the actions you can do now, best first."), Style.Muted, 12);
        hint.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        hint.ClipText = true;
        row.AddChild(hint);
        _incomeRefresh.Pressed += PaintIncome;
        row.AddChild(_incomeRefresh);
        _incomePlan.TooltipText = Lang.T("window.income.plan_tip", "Open the planner for the item the selected action makes.");
        _incomePlan.Pressed += PlanSelectedIncome;
        row.AddChild(_incomePlan);
        _incomeForm.AddChild(row);
        _incomeTable = new Tree
        {
            Columns = 5, HideRoot = true, SelectMode = Tree.SelectModeEnum.Row, ColumnTitlesVisible = true,
            CustomMinimumSize = new Vector2(0, 220)
        };
        string[] titles =
        {
            Lang.T("window.income.col_action", "Action"), Lang.T("window.income.col_makes", "Makes"),
            Lang.T("window.income.col_buy", "Gold/h, all supplied"), Lang.T("window.income.col_make", "Gold/h, from scratch"),
            Lang.T("window.income.col_bank", "Gold/h, with your bank"),
        };
        for (int c = 0; c < titles.Length; c++)
        {
            _incomeTable.SetColumnTitle(c, titles[c]);
            _incomeTable.SetColumnTitleAlignment(c, HorizontalAlignment.Left);
            _incomeTable.SetColumnExpand(c, c is 0 or 1);
        }
        _incomeTable.SetColumnCustomMinimumWidth(2, 140);
        _incomeTable.SetColumnCustomMinimumWidth(3, 140);
        _incomeTable.SetColumnCustomMinimumWidth(4, 160);
        _incomeTable.ItemSelected += () => _incomePlan.Disabled = _incomeTable.GetSelected() == null;
        _incomeForm.AddChild(_incomeTable);
        _incomeNote.ClipText = true;
        _incomeNote.MouseFilter = Control.MouseFilterEnum.Stop;
        _incomeNote.Text = _incomeNote.TooltipText = Lang.T("window.income.note", "Every item is valued at its sell price now (your selling bonuses count). All supplied: materials count at their sell price and only the action's own time counts. From scratch: nothing is supplied, so the time to make every material is part of the hour (cooking a fish includes catching it). With your bank: an hour of the action, using what the bank holds of each material and making the rest; this column ranks. Hunting, Herblore and fights are not ranked.");
        _incomeForm.AddChild(_incomeNote);
        form.AddChild(_incomeForm);
    }

    void PaintIncome()
    {
        _incomeTable.Clear();
        _incomePlan.Disabled = true;
        if (_game == null) return;
        TreeItem root = _incomeTable.CreateItem();
        try
        {
            List<Money.Row> rows = Money.Rank(_game);
            foreach (Money.Row r in rows.Take(IncomeRows))
            {
                TreeItem row = _incomeTable.CreateItem(root);
                row.SetMetadata(0, r.Product.Id);
                row.SetText(0, r.Outside == "" ? r.Group.Name : r.Group.Name + Lang.F("window.income.needs", "  (needs {items} from drops)", ("items", r.Outside)));
                if (r.Outside != "") for (int c = 0; c < 5; c++) row.SetCustomColor(c, Style.Muted);
                row.SetText(1, r.Product.DisplayName.GetPluralText(2));
                row.SetText(2, Money.Gp(r.Supplied));
                row.SetText(3, r.Scratch is { } make ? Money.Gp(make) : "-");
                row.SetText(4, Money.Gp(r.Bank));
                for (int c = 2; c < 5; c++) row.SetTextAlignment(c, HorizontalAlignment.Right);
                if (r.Outside == "") row.SetCustomColor(4, Style.Good);
                row.SetTooltipText(0, (r.Outside != "" ? Lang.F("window.income.outside_tip", "No skill makes {items}: you can only get them from monster drops (or by buying), so this is ranked last and its gold per hour assumes them at their sell price.", ("items", r.Outside)) + "\n" : "")
                    + Lang.F("window.income.each_tip", "Net per action with every material supplied: {net} gold.", ("net", Money.Gp(r.PerAction)))
                    + (r.Via != "" ? "\n" + Lang.F("window.income.via", "Making the rest of the materials yourself: {via}. The whole round takes {time} per action.", ("via", r.Via), ("time", Planner.Time(r.BankSeconds))) : ""));
            }
            if (rows.Count == 0) _incomeNote.Text = Lang.T("window.income.none", "No action with a known time and a sell price was found.");
        }
        catch (Exception e) { Queue.Log("Money: the ranking failed: " + e.Message); }
    }

    void PlanSelectedIncome()
    {
        string? id = _incomeTable.GetSelected()?.GetMetadata(0).AsString();
        if (string.IsNullOrEmpty(id)) return;
        _planPick.Select(id);
        _planMode.ButtonPressed = true;
    }
}
