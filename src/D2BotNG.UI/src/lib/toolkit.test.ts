import { describe, expect, it, vi } from "vitest";
import { loadToolkit } from "./toolkit";

// A package whose first load fails, the way a chunk fetch can, and whose second succeeds.
const { attempt } = vi.hoisted(() => ({ attempt: { count: 0 } }));
vi.mock("d2itemtoolkit", () => ({
  get TooltipEngine() {
    if (++attempt.count === 1) throw new Error("chunk failed to load");
    return { embedded: { name: "engine" }, forVariant: () => null };
  },
  isPackedStat: () => false,
}));

describe("loadToolkit", () => {
  it("tries again after a failed load instead of keeping the failure", async () => {
    await expect(loadToolkit()).rejects.toThrow("chunk failed to load");
    await expect(loadToolkit()).resolves.toEqual({ name: "engine" });
  });
});
