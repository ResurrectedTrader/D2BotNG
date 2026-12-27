import { create } from "@bufbuild/protobuf";
import { fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import { ProfileSchema } from "@/generated/profiles_pb";
import { ProfilesTable } from "./ProfilesTable";

vi.mock("@/stores/event-store", () => {
  const statuses = {};
  const none: never[] = [];
  return {
    useAllProfileStates: () => statuses,
    useFrameworks: () => none,
  };
});

vi.mock("@/hooks", () => {
  const mutation = { mutate: () => {}, isPending: false };
  const actions = {
    start: mutation,
    stop: mutation,
    showWindow: mutation,
    hideWindow: mutation,
    resetStats: mutation,
    rotateKey: mutation,
    releaseKey: mutation,
    triggerMule: mutation,
  };
  return {
    useProfileActions: () => actions,
    useHasHover: () => true,
    useIsLocalhost: () => false,
    useDirectoryListing: () => ({
      data: undefined,
      isLoading: false,
      error: null,
    }),
  };
});

// Render order: ungrouped first, then groups alphabetically.
const profiles = [
  create(ProfileSchema, { name: "Solo" }),
  create(ProfileSchema, { name: "Farm1", group: "Farm" }),
  create(ProfileSchema, { name: "Farm2", group: "Farm" }),
  create(ProfileSchema, { name: "Key1", group: "Keys" }),
];

function renderTable() {
  const onSelectionChange = vi.fn();
  render(
    <MemoryRouter>
      <ProfilesTable
        profiles={profiles}
        visibleColumns={[]}
        selectedProfiles={new Set()}
        onSelectionChange={onSelectionChange}
        onClone={() => {}}
        onDelete={() => {}}
        onDeleteMultiple={() => {}}
      />
    </MemoryRouter>,
  );
  const lastSelection = () =>
    [...(onSelectionChange.mock.lastCall?.[0] as Set<string>)].sort();
  return { lastSelection };
}

function toggleGroup(name: string) {
  const header = screen.getByText(name).closest("tr")!;
  fireEvent.click(header.querySelector("button")!);
}

describe("ProfilesTable shift-click", () => {
  it("does not select profiles hidden in a collapsed group", () => {
    const { lastSelection } = renderTable();
    toggleGroup("Farm");
    expect(screen.queryByText("Farm1")).toBeNull();

    fireEvent.click(screen.getByText("Solo"));
    fireEvent.click(screen.getByText("Key1"), { shiftKey: true });

    expect(lastSelection()).toEqual(["Key1", "Solo"]);
  });

  it("selects the whole range when every group is expanded", () => {
    const { lastSelection } = renderTable();

    fireEvent.click(screen.getByText("Solo"));
    fireEvent.click(screen.getByText("Key1"), { shiftKey: true });

    expect(lastSelection()).toEqual(["Farm1", "Farm2", "Key1", "Solo"]);
  });
});
