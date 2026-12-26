import { create } from "@bufbuild/protobuf";
import { fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { ProfileSchema } from "@/generated/profiles_pb";
import type { ProfileWithStatusData } from "@/stores/event-store";
import { ProfilesPage } from "./ProfilesPage";

// The profiles the page sees; replaced between renders to simulate the stream.
let profiles: ProfileWithStatusData[] = [];

vi.mock("@/stores/event-store", () => ({
  useProfiles: () => profiles,
  useIsLoading: () => false,
  useFrameworks: () => [],
}));

vi.mock("@/hooks", () => {
  const mutation = { mutate: () => {}, isPending: false };
  return {
    useDeleteProfile: () => mutation,
    useProfileActions: () => ({
      start: mutation,
      stop: mutation,
      showWindow: mutation,
      hideWindow: mutation,
    }),
    useDeleteDialog: () => ({
      deleteTarget: null,
      isOpen: false,
      requestDelete: () => {},
      confirmDelete: () => {},
      cancelDelete: () => {},
    }),
    useIsLocalhost: () => false,
    useProfileTableColumns: () => ({
      isColumnVisible: () => true,
      toggleColumn: () => {},
    }),
    useScrollRestoration: () => {},
    PROFILE_COLUMNS: [],
  };
});

// The table is where a selection is made; a button per profile stands in for it.
vi.mock("./ProfilesTable", () => ({
  ProfilesTable: ({
    profiles,
    onSelectionChange,
  }: {
    profiles: { name: string }[];
    onSelectionChange: (selected: Set<string>) => void;
  }) => (
    <div>
      {profiles.map((p) => (
        <button
          key={p.name}
          onClick={() => onSelectionChange(new Set([p.name]))}
        >
          select {p.name}
        </button>
      ))}
    </div>
  ),
}));

function withProfiles(...names: string[]) {
  profiles = names.map((name) => ({
    profile: create(ProfileSchema, { name }),
  })) as ProfileWithStatusData[];
}

// A fresh element each time: re-rendering the same one is a no-op to React.
const page = () => (
  <MemoryRouter>
    <ProfilesPage />
  </MemoryRouter>
);

function startButton() {
  return screen.getByRole("button", { name: /^Start/ });
}

describe("ProfilesPage selection", () => {
  beforeEach(() => withProfiles("Bot1", "Bot2"));

  it("drops a selected profile once it no longer exists", () => {
    const view = render(page());
    fireEvent.click(screen.getByText("select Bot1"));
    expect(startButton().textContent).toBe("Start (1)");

    // Bot1 deleted (or renamed) elsewhere.
    withProfiles("Bot2");
    view.rerender(page());
    expect(startButton().textContent).toBe("Start All");

    // A new profile under the old name is not selected by inheritance.
    withProfiles("Bot1", "Bot2");
    view.rerender(page());
    expect(startButton().textContent).toBe("Start All");
  });

  it("keeps a selection whose profiles all still exist", () => {
    const view = render(page());
    fireEvent.click(screen.getByText("select Bot2"));

    withProfiles("Bot2", "Bot3");
    view.rerender(page());
    expect(startButton().textContent).toBe("Start (1)");
  });
});
