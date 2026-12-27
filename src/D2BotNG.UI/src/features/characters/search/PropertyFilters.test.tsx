import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import type { TooltipEngine } from "d2itemtoolkit";
import { EMPTY_PROPERTIES, type PropertyFilters } from "./searchRequest";
import { PropertyFilterPanel } from "./PropertyFilters";

/** Just enough of the tables for the panel: two bases, both with appearance variants. */
const BASES = [
  { code: "rin", name: "Ring" },
  { code: "amu", name: "Amulet" },
];

const engine = {
  items: {
    rowCount: BASES.length,
    tryResolve: (id: number) => id < BASES.length,
    getString: (id: number, column: string) =>
      column === "name" ? BASES[id].name : "",
    code: (id: number) => BASES[id].code,
  },
  // One type, "ring", whose only base is the ring.
  types: { rowCount: 1, codeAt: () => "ring" },
  sets: { pieceCount: 0, pieceAt: () => null },
  classIdsOfType: (code: string) => (code === "ring" ? [0] : []),
  data: {
    strings: { getByIndex: () => null, getIndexByKey: () => -1 },
  },
} as unknown as TooltipEngine;

const ring = { kind: "base", id: 0, name: "Ring" } as const;
const amulet = { kind: "base", id: 1, name: "Amulet" } as const;

function renderPanel(filters: PropertyFilters) {
  const onChange = vi.fn();
  render(
    <PropertyFilterPanel
      filters={filters}
      onChange={onChange}
      characters={[]}
      engine={engine}
    />,
  );
  return onChange;
}

/** Opens the Item picker, whose box reads the current picks, and toggles `name`. */
function toggleItem(current: string, name: string) {
  fireEvent.focus(screen.getByPlaceholderText(current));
  fireEvent.click(screen.getByRole("button", { name: new RegExp(name) }));
}

describe("the appearance filter", () => {
  it("is dropped when the item it belonged to is", () => {
    const onChange = renderPanel({
      ...EMPTY_PROPERTIES,
      items: [ring],
      gfxIndexes: [2],
    });
    // The picker is on screen while one base with variants is named.
    expect(screen.getByText("Appearance")).toBeTruthy();

    toggleItem("Ring", "Ring");
    expect(onChange).toHaveBeenLastCalledWith(
      expect.objectContaining({ items: [], gfxIndexes: [] }),
    );
  });

  it("is dropped when the base changes, since a variant number is the base's", () => {
    const onChange = renderPanel({
      ...EMPTY_PROPERTIES,
      items: [ring],
      gfxIndexes: [2],
    });
    toggleItem("Ring", "Amulet");
    expect(onChange).toHaveBeenLastCalledWith(
      expect.objectContaining({ items: [ring, amulet], gfxIndexes: [] }),
    );
  });

  it("stays while the picks still narrow to the same base", () => {
    const onChange = renderPanel({
      ...EMPTY_PROPERTIES,
      items: [ring],
      gfxIndexes: [2],
    });
    fireEvent.focus(screen.getByPlaceholderText("Any type"));
    fireEvent.click(screen.getByRole("button", { name: "ring" }));
    expect(onChange).toHaveBeenLastCalledWith(
      expect.objectContaining({ itemTypes: [0], gfxIndexes: [2] }),
    );
  });
});
