import { describe, expect, it } from "vitest";
import { create } from "@bufbuild/protobuf";
import { SearchItemsRequestSchema } from "@/generated/captures_pb";
import { useItemSearchState } from "./searchState";

describe("item search state", () => {
  it("makes every submission a new search, even of the same request", () => {
    const request = create(SearchItemsRequestSchema, { qualities: [7] });
    const { setSubmitted, reset } = useItemSearchState.getState();

    setSubmitted(request);
    const first = useItemSearchState.getState().searchId;
    setSubmitted(request);
    const second = useItemSearchState.getState().searchId;
    expect(second).not.toBe(first);

    // Reset must not rewind the count onto a number an earlier search is cached under.
    reset();
    setSubmitted(request);
    expect(useItemSearchState.getState().searchId).toBeGreaterThan(second);
  });
});
