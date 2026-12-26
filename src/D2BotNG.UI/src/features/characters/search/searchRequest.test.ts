import { beforeAll, describe, expect, it } from "vitest";
import { GameVariant } from "@/generated/captures_pb";
import { loadToolkit } from "@/lib/toolkit";
import { buildStatCatalog, type StatFilterOption } from "./statCatalog";
import {
  buildSearchRequest,
  DEFAULT_SORT,
  EMPTY_PROPERTIES,
  emptyStatGroup,
} from "./searchRequest";

/** ItemStatCost rows these tests bound. */
const STAT_MAX_LIFE = 7; // valShift 8
const STAT_REPAIR_DURABILITY = 252; // descFunc 11, repairs per 100 seconds

let catalog: StatFilterOption[];

beforeAll(async () => {
  catalog = buildStatCatalog(await loadToolkit());
});

/** The plain option carrying `statId` — possibly beside other sources sharing its wording. */
function optionFor(statId: number): StatFilterOption {
  const option = catalog.find(
    (o) =>
      !o.requireAll &&
      !o.rangeMaxStatIds &&
      o.terms.some((t) => t.statIds.includes(statId) && t.layer === undefined),
  );
  if (!option) throw new Error(`no option for stat ${statId}`);
  return option;
}

/** The condition a single bounded row sends for `statId`. */
function conditionOf(statId: number, min: string, max: string) {
  const group = emptyStatGroup(1);
  group.rows = [{ ...group.rows[0], option: optionFor(statId), min, max }];
  const request = buildSearchRequest(
    EMPTY_PROPERTIES,
    [group],
    DEFAULT_SORT,
    0,
    48,
    GameVariant.LOD_114D,
  );
  const condition = [
    ...request.conditions,
    ...request.groups.flatMap((g) => g.conditions),
  ].find((c) => c.statIds.includes(statId));
  if (!condition) throw new Error(`no condition for stat ${statId}`);
  return condition;
}

/** A condition's value bounds, absent ends as undefined. */
function bounds(condition: { minValue?: number; maxValue?: number }) {
  return [condition.minValue, condition.maxValue];
}

describe("stat bounds", () => {
  it("scales an ordinary bound by the stat's shift", () => {
    expect(bounds(conditionOf(STAT_MAX_LIFE, "100", ""))).toEqual([
      100 * 256,
      undefined,
    ]);
  });

  it("holds a bound past int32 at the edge instead of wrapping it", () => {
    // 10,000,000 << 8 wraps to a negative number in 32 bits, which matched almost every item.
    const condition = conditionOf(STAT_MAX_LIFE, "10000000", "-10000000");
    expect(condition.minValue).toBe(2147483647);
    expect(condition.maxValue).toBe(-2147483648);
  });

  it("swaps the ends of a repair period, which is stored as a rate", () => {
    // "Repairs 1 durability in 10 to 20 seconds": a longer period is a slower rate, so the
    // shortest period bounds the rate from ABOVE. Rate 5 prints 20 seconds and rate 10 prints 10.
    expect(bounds(conditionOf(STAT_REPAIR_DURABILITY, "10", "20"))).toEqual([
      5, 10,
    ]);
  });

  it("bounds a repair period at the exact edge of what prints within it", () => {
    // Rate 3 prints 33 seconds and rate 4 prints 25, so "at most 30 seconds" starts at 4 — the
    // plain reciprocal, 100 / 30 = 3, let a 33-second item through.
    expect(bounds(conditionOf(STAT_REPAIR_DURABILITY, "", "30"))).toEqual([
      4,
      undefined,
    ]);
    expect(bounds(conditionOf(STAT_REPAIR_DURABILITY, "30", ""))).toEqual([
      undefined,
      3,
    ]);
  });
});
