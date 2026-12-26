import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "@testing-library/react";
import { create } from "@bufbuild/protobuf";
import {
  CharacterSummarySchema,
  GameVariant,
  SearchItemsRequestSchema,
} from "@/generated/captures_pb";
import { EMPTY_PROPERTIES } from "./searchRequest";
import { useItemSearchState } from "./searchState";
import { ItemSearchTab } from "./ItemSearchTab";

// jsdom has no matchMedia, and a hook module reads it on import.
vi.hoisted(() => {
  window.matchMedia = ((media: string) => ({
    matches: false,
    media,
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
});

// The tables and the store are beside the point here: this is about which game the filters are in.
vi.mock("@/hooks/useToolkit", () => ({ useToolkit: () => null }));
vi.mock("@/hooks/useItemSearch", () => ({
  useItemSearch: () => ({
    data: undefined,
    isFetching: false,
    isFetchingNextPage: false,
    hasNextPage: false,
    fetchNextPage: vi.fn(),
    error: null,
  }),
  searchRejectionMessage: () => null,
}));

function character(name: string, variant: GameVariant) {
  return create(CharacterSummarySchema, {
    key: { profile: name, name },
    game: { variant },
  });
}

const lod = character("Lod", GameVariant.LOD_114D);
const d2r = character("D2r", GameVariant.RESURRECTED);

describe("the searched game", () => {
  beforeEach(() => {
    useItemSearchState.getState().chooseVariant(GameVariant.RESURRECTED);
  });

  it("starts the search over when the chosen game's captures go", () => {
    const { rerender } = render(<ItemSearchTab characters={[lod, d2r]} />);

    // A D2R search, built from D2R's tables and already answered.
    const request = create(SearchItemsRequestSchema, { qualities: [7] });
    useItemSearchState.setState({
      properties: { ...EMPTY_PROPERTIES, itemTypes: [5] },
      submitted: request,
    });

    // Nothing has changed game yet, so nothing is cleared.
    rerender(<ItemSearchTab characters={[lod, d2r]} />);
    expect(useItemSearchState.getState().submitted).toBe(request);

    // The D2R character is forgotten: the tab falls back to LoD, and type 5 means something else.
    rerender(<ItemSearchTab characters={[lod]} />);
    const state = useItemSearchState.getState();
    expect(state.variant).toBe(GameVariant.LOD_114D);
    expect(state.properties).toEqual(EMPTY_PROPERTIES);
    expect(state.submitted).toBeNull();
  });

  it("keeps the search when the list is empty for a moment", () => {
    render(<ItemSearchTab characters={[]} />);
    const state = useItemSearchState.getState();
    expect(state.variant).toBe(GameVariant.RESURRECTED);
  });
});
