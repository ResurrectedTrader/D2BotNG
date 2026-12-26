import { describe, expect, it } from "vitest";
import { GameVariant } from "@/generated/captures_pb";
import type { StatFilterOption } from "./statCatalog";
import {
  buildSearchRequest,
  DEFAULT_SORT,
  EMPTY_PROPERTIES,
  emptyStatRow,
  requestHasFilter,
  type StatFilterGroup,
} from "./searchRequest";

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

function group(minMatches: string, atMost: boolean): StatFilterGroup {
  return {
    id: 1,
    rows: [0, 1, 2].map((i) => ({
      ...emptyStatRow(i + 1),
      option: option(100 + i),
    })),
    minMatches,
    atMost,
  };
}

function build(groups: StatFilterGroup[]) {
  return buildSearchRequest(
    EMPTY_PROPERTIES,
    groups,
    DEFAULT_SORT,
    0,
    48,
    GameVariant.LOD_114D,
  );
}

describe("counted stat groups", () => {
  it("reads a blank 'at least' as all of the rows", () => {
    const request = build([group("", false)]);
    expect(request.conditions.map((c) => c.statIds)).toEqual([
      [100],
      [101],
      [102],
    ]);
    expect(request.groups).toEqual([]);
  });

  it("reads a blank 'at most' as no bound, never as all of the rows", () => {
    const request = build([group("", true)]);
    expect(request.conditions).toEqual([]);
    expect(request.groups).toEqual([]);
    expect(requestHasFilter(request)).toBe(false);
  });

  it("sends 'at most 1' as not at least 2", () => {
    const request = build([group("1", true)]);
    expect(request.conditions).toEqual([]);
    expect(request.groups).toHaveLength(1);
    expect(request.groups[0]).toMatchObject({ minMatches: 2, negate: true });
  });
});
