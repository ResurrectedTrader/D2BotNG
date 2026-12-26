import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { create } from "@bufbuild/protobuf";
import {
  CharacterSummarySchema,
  ItemMatchSchema,
  SearchItemsRequestSchema,
  SearchItemsResponseSchema,
} from "@/generated/captures_pb";
import { useItemSearch } from "@/hooks/useItemSearch";
import { useItemSearchState } from "./searchState";
import { ItemSearchTab } from "./ItemSearchTab";

// jsdom has neither, and the tab needs both: a hook module reads matchMedia on import, and the
// end of the result list is watched. This observer reports the end as in view straight away.
vi.hoisted(() => {
  window.matchMedia = ((media: string) => ({
    matches: false,
    media,
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
  window.IntersectionObserver = class {
    constructor(private callback: IntersectionObserverCallback) {}
    observe() {
      this.callback(
        [{ isIntersecting: true } as IntersectionObserverEntry],
        this as unknown as IntersectionObserver,
      );
    }
    disconnect() {}
  } as unknown as typeof IntersectionObserver;
});

vi.mock("@/hooks/useToolkit", () => ({ useToolkit: () => null }));
vi.mock("@/hooks/useItemSearch", () => ({
  useItemSearch: vi.fn(),
  searchRejectionMessage: () => null,
}));
// The rows themselves are beside the point: only whether they are still on screen.
vi.mock("./SearchResults", () => ({
  SearchResults: ({ matches }: { matches: unknown[] }) => (
    <p>{matches.length} rows</p>
  ),
}));

const search = vi.mocked(useItemSearch);
const characters = [
  create(CharacterSummarySchema, { key: { profile: "Bot", name: "Sorc" } }),
];

describe("loading more results", () => {
  beforeEach(() => {
    useItemSearchState.setState({
      submitted: create(SearchItemsRequestSchema, { qualities: [7] }),
    });
  });

  it("keeps the rows already shown when the next slice fails", () => {
    const fetchNextPage = vi.fn();
    const page = create(SearchItemsResponseSchema, {
      total: 100,
      results: [create(ItemMatchSchema), create(ItemMatchSchema)],
    });
    search.mockReturnValue({
      data: { pages: [page], pageParams: [0] },
      isFetching: false,
      isFetchingNextPage: false,
      hasNextPage: true,
      fetchNextPage,
      error: new Error("connection lost"),
    } as unknown as ReturnType<typeof useItemSearch>);

    render(<ItemSearchTab characters={characters} />);

    expect(screen.getByText("2 rows")).toBeTruthy();
    expect(
      screen.getByText(/Loading more failed: connection lost/),
    ).toBeTruthy();
    // The end of the list is in view, but a failed slice is not asked for again on its own.
    expect(fetchNextPage).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(fetchNextPage).toHaveBeenCalledTimes(1);
  });

  it("still shows a failed search as an error in place of results", () => {
    search.mockReturnValue({
      data: undefined,
      isFetching: false,
      isFetchingNextPage: false,
      hasNextPage: false,
      fetchNextPage: vi.fn(),
      error: new Error("connection lost"),
    } as unknown as ReturnType<typeof useItemSearch>);

    render(<ItemSearchTab characters={characters} />);

    expect(screen.getByText("connection lost")).toBeTruthy();
    expect(screen.queryByText(/rows/)).toBeNull();
  });
});
