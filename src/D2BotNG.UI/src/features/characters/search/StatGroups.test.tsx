import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import type { StatFilterOption } from "./statCatalog";
import { emptyStatRow, type StatFilterGroup } from "./searchRequest";
import { StatGroups } from "./StatGroups";

function option(statId: number): StatFilterOption {
  return {
    key: `stat:${statId}`,
    label: `+# stat ${statId}`,
    terms: [{ statIds: [statId], toRaw: (n) => n }],
    requireAll: false,
    valueBound: true,
    levelBound: false,
    levelMask: 0,
    priority: 0,
  };
}

function renderGroup(minMatches: string, atMost: boolean) {
  const group: StatFilterGroup = {
    id: 1,
    rows: [
      { ...emptyStatRow(1), option: option(100) },
      { ...emptyStatRow(2), option: option(101) },
    ],
    minMatches,
    atMost,
  };
  const onChange = vi.fn();
  render(<StatGroups catalog={[]} groups={[group]} onChange={onChange} />);
  return onChange;
}

/** Opens the group's mode picker and chooses `label`. */
function chooseMode(current: string, label: string) {
  fireEvent.click(screen.getByRole("button", { name: current }));
  fireEvent.click(screen.getByRole("button", { name: label }));
}

describe("a group's count mode", () => {
  it("brings 'at most 0' up to 1 when switched to 'at least'", () => {
    const onChange = renderGroup("0", true);
    chooseMode("at most", "at least");
    expect(onChange).toHaveBeenCalledWith([
      expect.objectContaining({ atMost: false, minMatches: "1" }),
    ]);
  });

  it("leaves a blank count blank", () => {
    const onChange = renderGroup("", false);
    chooseMode("at least", "at most");
    expect(onChange).toHaveBeenCalledWith([
      expect.objectContaining({ atMost: true, minMatches: "" }),
    ]);
  });
});
