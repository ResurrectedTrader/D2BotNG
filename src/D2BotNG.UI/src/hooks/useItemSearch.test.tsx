import { describe, expect, it, vi } from "vitest";
import type { ReactNode } from "react";
import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { create } from "@bufbuild/protobuf";
import {
  SearchItemsRequestSchema,
  SearchItemsResponseSchema,
} from "@/generated/captures_pb";
import { captureClient } from "@/lib/grpc-client";
import { useItemSearch } from "./useItemSearch";

vi.mock("@/lib/grpc-client", () => ({
  captureClient: { searchItems: vi.fn() },
}));

const searchItems = vi.mocked(captureClient.searchItems);

function wrapper() {
  const client = new QueryClient();
  return ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
}

describe("useItemSearch", () => {
  it("asks the store again when the same request is searched again", async () => {
    searchItems.mockResolvedValue(
      create(SearchItemsResponseSchema, { total: 0 }),
    );
    const request = create(SearchItemsRequestSchema, { qualities: [7] });

    const { result, rerender } = renderHook(
      ({ id }) => useItemSearch(request, id),
      { wrapper: wrapper(), initialProps: { id: 1 } },
    );
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(searchItems).toHaveBeenCalledTimes(1);

    // A re-render of the same submission is not a new question: answered from the cache.
    rerender({ id: 1 });
    expect(searchItems).toHaveBeenCalledTimes(1);

    // Pressing Search again on unchanged filters is.
    rerender({ id: 2 });
    await waitFor(() => expect(searchItems).toHaveBeenCalledTimes(2));
  });
});
