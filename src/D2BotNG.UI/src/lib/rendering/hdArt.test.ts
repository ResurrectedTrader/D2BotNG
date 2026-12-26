import { afterEach, describe, expect, it, vi } from "vitest";
import { hasHdSprite } from "./hdRenderer";
import { uiSpriteUrl } from "./hdUi";

/** A fetch that fails once, as a dropped connection does, then answers with `body`. */
function flakyFetch(body: unknown) {
  return vi
    .fn()
    .mockRejectedValueOnce(new TypeError("Failed to fetch"))
    .mockResolvedValue({ ok: true, json: async () => body });
}

describe("D2R art indexes", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("fetches the item art index again after a failed fetch", async () => {
    const fetch = flakyFetch({ items: { amu: {} } });
    vi.stubGlobal("fetch", fetch);

    await expect(hasHdSprite("amu")).rejects.toThrow("Failed to fetch");
    await expect(hasHdSprite("amu")).resolves.toBe(true);
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it("fetches the panel art index again after a failed fetch", async () => {
    const fetch = flakyFetch({ sprites: {} });
    vi.stubGlobal("fetch", fetch);

    await expect(uiSpriteUrl("panel")).rejects.toThrow("Failed to fetch");
    await expect(uiSpriteUrl("panel")).resolves.toBeNull();
    expect(fetch).toHaveBeenCalledTimes(2);
  });
});
