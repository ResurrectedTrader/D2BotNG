/**
 * ProfilesPage component
 *
 * Main page for displaying and managing profiles.
 * Includes bulk actions and a table of all profiles.
 */

import { useCallback, useEffect, useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import {
  Button,
  EmptyState,
  Card,
  LoadingSpinner,
  ConfirmationDialog,
  DeleteConfirmationDialog,
  Dropdown,
  type DropdownItem,
} from "@/components/ui";
import {
  useDeleteProfile,
  useProfileActions,
  useDeleteDialog,
  useIsLocalhost,
  useProfileTableColumns,
  useScrollRestoration,
  PROFILE_COLUMNS,
} from "@/hooks";
import { useProfiles, useIsLoading, useFrameworks } from "@/stores/event-store";
import type { Profile } from "@/generated/profiles_pb";
import { canStart, canStop, isActive } from "./profile-states";
import { ProfilesTable } from "./ProfilesTable";
import {
  PlayIcon,
  StopIcon,
  EyeIcon,
  EyeSlashIcon,
  PlusIcon,
  UserGroupIcon,
  ArrowPathIcon,
  ViewColumnsIcon,
} from "@heroicons/react/24/outline";

export function ProfilesPage() {
  const navigate = useNavigate();
  useScrollRestoration();
  // Get profiles from event store - data arrives via event stream
  const isLoading = useIsLoading();
  const profilesData = useProfiles();
  const profiles = profilesData.map((p) => p.profile);
  const deleteProfile = useDeleteProfile();
  const actions = useProfileActions();
  const isLocalhost = useIsLocalhost();

  // Column visibility
  const frameworksData = useFrameworks();
  const multipleFrameworks = frameworksData.length > 1;
  const multipleGameTypes =
    new Set(frameworksData.map((f) => f.framework.gameType)).size > 1;
  const { isColumnVisible, toggleColumn } = useProfileTableColumns();

  // Framework and Game are constant columns until their values can actually differ
  // between profiles, so keep each out of the table and the picker until then.
  const availableColumns = useMemo(
    () =>
      PROFILE_COLUMNS.filter((col) => {
        if (col.key === "framework") return multipleFrameworks;
        if (col.key === "gameType") return multipleGameTypes;
        return true;
      }),
    [multipleFrameworks, multipleGameTypes],
  );

  const visibleColumns = useMemo(
    () => availableColumns.filter((col) => isColumnVisible(col.key)),
    [availableColumns, isColumnVisible],
  );

  const columnSelectorItems: DropdownItem[] = availableColumns.map((col) => ({
    label: col.label,
    checked: isColumnVisible(col.key),
    onClick: () => toggleColumn(col.key),
  }));

  // Selected profiles for bulk actions
  const [selectedProfiles, setSelectedProfiles] = useState<Set<string>>(
    new Set(),
  );

  // Drop names that no longer exist (deleted or renamed, here or elsewhere). Left in,
  // they keep the bulk buttons in selection mode — "Start (0)" instead of "Start All"
  // once every selected profile is gone — and would reselect a profile later
  // created under the same name.
  useEffect(() => {
    const names = new Set(profilesData.map((p) => p.profile.name));
    setSelectedProfiles((prev) => {
      const kept = [...prev].filter((name) => names.has(name));
      return kept.length === prev.size ? prev : new Set(kept);
    });
  }, [profilesData]);

  // Escape clears the multi-select, unless a dialog is open (Escape closes it instead).
  useEffect(() => {
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      if (document.querySelector('[role="dialog"]')) return;
      setSelectedProfiles((prev) => (prev.size > 0 ? new Set() : prev));
    };
    window.addEventListener("keydown", handleKeyDown);
    return () => window.removeEventListener("keydown", handleKeyDown);
  }, []);

  // Single-profile delete dialog
  const {
    deleteTarget,
    isOpen: isDeleteDialogOpen,
    requestDelete,
    confirmDelete,
    cancelDelete,
  } = useDeleteDialog<Profile, string[]>(deleteProfile, (name) => [name]);

  // Multi-profile delete state
  const [deleteNames, setDeleteNames] = useState<string[] | null>(null);

  // "Stop All" confirmation — only when nothing is selected, i.e. the button really
  // does mean every profile. An explicit selection is already a deliberate act.
  //
  // Deliberately a flag rather than a captured list of names: the fleet keeps moving
  // while the dialog is open (crash restarts, schedule starts, key rollovers), so a
  // list frozen at click time would quietly leave behind anything that started in the
  // meantime — a "Stop All" that doesn't. The live list is read on confirm; the count
  // below is only for the wording.
  const [confirmingStopAll, setConfirmingStopAll] = useState(false);

  const handleDeleteMultiple = useCallback((names: string[]) => {
    setDeleteNames(names);
  }, []);

  const confirmDeleteMultiple = useCallback(() => {
    if (deleteNames) {
      deleteProfile.mutate(deleteNames);
      setDeleteNames(null);
    }
  }, [deleteNames, deleteProfile]);

  const cancelDeleteMultiple = useCallback(() => {
    setDeleteNames(null);
  }, []);

  const handleNewProfile = useCallback(() => {
    navigate("/profiles/new");
  }, [navigate]);

  const handleClone = useCallback(
    (profile: Profile) => {
      // Navigate to new profile page with clone source
      navigate(`/profiles/new?clone=${encodeURIComponent(profile.name)}`);
    },
    [navigate],
  );

  const hasProfiles = profiles && profiles.length > 0;

  // Calculate profile state counts for bulk actions (mirrors backend state machine)
  // If profiles are selected, only include those; otherwise include all
  const { startableNames, stoppableNames, hiddenNames, visibleNames } =
    useMemo(() => {
      const startable: string[] = [];
      const stoppable: string[] = [];
      const hidden: string[] = [];
      const visible: string[] = [];

      const hasSelection = selectedProfiles.size > 0;

      for (const { profile, status } of profilesData) {
        // If we have a selection, only include selected profiles
        if (hasSelection && !selectedProfiles.has(profile.name)) continue;

        const state = status?.state;

        if (canStart(state)) startable.push(profile.name);
        if (canStop(state)) stoppable.push(profile.name);

        // Window visibility only matters when actively running
        if (isActive(state)) {
          if (status?.windowVisible) visible.push(profile.name);
          else hidden.push(profile.name);
        }
      }

      return {
        startableNames: startable,
        stoppableNames: stoppable,
        hiddenNames: hidden,
        visibleNames: visible,
      };
    }, [profilesData, selectedProfiles]);

  // Loading state - waiting for initial data from event stream
  if (isLoading) {
    return <LoadingSpinner fullPage />;
  }

  return (
    <div className="space-y-4">
      {/* Sticky header */}
      <div className="sticky top-0 z-20 bg-zinc-950 -mx-4 px-4 sm:-mx-6 sm:px-6 lg:-mx-8 lg:px-8 pt-4 pb-3 border-b border-zinc-800/50">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h1 className="text-lg font-bold text-zinc-100">Profiles</h1>
          <div className="flex flex-wrap items-center gap-2">
            {hasProfiles && (
              <>
                <Button
                  variant="secondary"
                  size="sm"
                  onClick={() => actions.start.mutate(startableNames)}
                  disabled={
                    startableNames.length === 0 || actions.start.isPending
                  }
                >
                  {actions.start.isPending ? (
                    <ArrowPathIcon className="h-4 w-4 animate-spin" />
                  ) : (
                    <PlayIcon className="h-4 w-4" />
                  )}
                  {selectedProfiles.size > 0
                    ? `Start (${startableNames.length})`
                    : "Start All"}
                </Button>
                <Button
                  variant="secondary"
                  size="sm"
                  onClick={() =>
                    selectedProfiles.size === 0
                      ? setConfirmingStopAll(true)
                      : actions.stop.mutate(stoppableNames)
                  }
                  disabled={
                    stoppableNames.length === 0 || actions.stop.isPending
                  }
                >
                  {actions.stop.isPending ? (
                    <ArrowPathIcon className="h-4 w-4 animate-spin" />
                  ) : (
                    <StopIcon className="h-4 w-4" />
                  )}
                  {selectedProfiles.size > 0
                    ? `Stop (${stoppableNames.length})`
                    : "Stop All"}
                </Button>
                {isLocalhost && (
                  <>
                    <Button
                      variant="secondary"
                      size="sm"
                      onClick={() => actions.showWindow.mutate(hiddenNames)}
                      disabled={
                        hiddenNames.length === 0 || actions.showWindow.isPending
                      }
                    >
                      {actions.showWindow.isPending ? (
                        <ArrowPathIcon className="h-4 w-4 animate-spin" />
                      ) : (
                        <EyeIcon className="h-4 w-4" />
                      )}
                      {selectedProfiles.size > 0
                        ? `Show (${hiddenNames.length})`
                        : "Show All"}
                    </Button>
                    <Button
                      variant="secondary"
                      size="sm"
                      onClick={() => actions.hideWindow.mutate(visibleNames)}
                      disabled={
                        visibleNames.length === 0 ||
                        actions.hideWindow.isPending
                      }
                    >
                      {actions.hideWindow.isPending ? (
                        <ArrowPathIcon className="h-4 w-4 animate-spin" />
                      ) : (
                        <EyeSlashIcon className="h-4 w-4" />
                      )}
                      {selectedProfiles.size > 0
                        ? `Hide (${visibleNames.length})`
                        : "Hide All"}
                    </Button>
                  </>
                )}
              </>
            )}
            <Button onClick={handleNewProfile} size="sm">
              <PlusIcon className="h-4 w-4" />
              New Profile
            </Button>
            {hasProfiles && (
              <Dropdown
                items={columnSelectorItems}
                trigger={
                  <ViewColumnsIcon className="h-5 w-5" aria-hidden="true" />
                }
              />
            )}
          </div>
        </div>
      </div>

      {/* Content */}
      {hasProfiles ? (
        <Card className="overflow-hidden">
          <ProfilesTable
            profiles={profiles}
            visibleColumns={visibleColumns}
            selectedProfiles={selectedProfiles}
            onSelectionChange={setSelectedProfiles}
            onClone={handleClone}
            onDelete={requestDelete}
            onDeleteMultiple={handleDeleteMultiple}
          />
        </Card>
      ) : (
        <EmptyState
          icon={UserGroupIcon}
          title="No profiles yet"
          description="Create your first profile to start botting."
          action={
            <Button onClick={handleNewProfile}>
              <PlusIcon className="h-4 w-4" />
              Create Profile
            </Button>
          }
        />
      )}

      {/* Single delete confirmation dialog */}
      <DeleteConfirmationDialog
        open={isDeleteDialogOpen}
        entityType="Profile"
        entityName={deleteTarget?.name ?? ""}
        warningMessage="All profile data including statistics will be permanently deleted."
        isPending={deleteProfile.isPending}
        onConfirm={confirmDelete}
        onCancel={cancelDelete}
      />

      {/* Multi-delete confirmation dialog */}
      <DeleteConfirmationDialog
        open={deleteNames !== null}
        entityType="Profiles"
        entityName={`${deleteNames?.length ?? 0} profiles`}
        warningMessage="All profile data including statistics will be permanently deleted for all selected profiles."
        isPending={deleteProfile.isPending}
        onConfirm={confirmDeleteMultiple}
        onCancel={cancelDeleteMultiple}
      />

      {/* Bulk stop confirmation dialog */}
      <ConfirmationDialog
        open={confirmingStopAll}
        title="Stop All"
        description={`This will stop all ${stoppableNames.length} profiles that aren't already stopped.`}
        message="Any game still running is asked to close, then killed if it doesn't. Anything in progress — a run, a hunt, a mule trip — is lost."
        confirmLabel={`Stop ${stoppableNames.length}`}
        onConfirm={() => {
          actions.stop.mutate(stoppableNames);
          setConfirmingStopAll(false);
        }}
        onCancel={() => setConfirmingStopAll(false)}
      />
    </div>
  );
}
