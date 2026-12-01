package com.harteex.todos;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.DialogInterface;
import android.util.Log;
import android.view.Menu;
import android.view.MenuItem;
import android.widget.Toast;
import java.lang.ref.WeakReference;
import java.util.Collections;
import java.util.HashSet;

/**
 * "Clear completed tasks" in a list's menu.
 *
 * Hooks (smali, marked "# PATCH: clear completed"):
 *  - ToolbarMain, after inflating tasks_view_menu:  onMenuCreated(menu, toolbar)
 *  - ToolbarMain.D(folder, ...), on every list switch: onFolder(folder)
 *  - TodoMainActivity.onOptionsItemSelected, first:   onMenuItem(activity, item, tasksViewFragment, folder)
 *
 * The completed tasks are read from the app's database (same query as the "Completed N" counter,
 * FetchCompletedTasksCountUseCase), so a collapsed "Completed" section doesn't matter. Deleting uses the
 * app's own DeleteTasksUseCase (same as selecting tasks and deleting them): the server just receives
 * normal DELETEs and other devices see normal deletions.
 */
public final class ClearCompleted {
    private static final String TAG = "ClearCompleted";
    private static WeakReference<MenuItem> menuItem = new WeakReference<>(null);
    private static boolean isList;

    private ClearCompleted() {
    }

    private static int id(Context context, String name, String type) {
        return context.getResources().getIdentifier(name, type, context.getPackageName());
    }

    private static String str(Context context, String name) {
        int id = id(context, name, "string");
        return id == 0 ? name : context.getString(id);
    }

    /** Remember our menu item (the menu is created after the first list is shown, or again later). */
    public static void onMenuCreated(Menu menu, android.view.View toolbar) {
        int id = id(toolbar.getContext(), "action_clear_completed", "id");
        MenuItem item = id == 0 ? null : menu.findItem(id);
        menuItem = new WeakReference<>(item);
        if (item != null) {
            item.setVisible(isList);
        }
    }

    /** Only real lists (pi.r2 = TaskFolder view model), not My Day / Important / Planned etc. */
    public static void onFolder(Object folder) {
        isList = folder instanceof pi.r2;
        MenuItem item = menuItem.get();
        if (item != null) {
            item.setVisible(isList);
        }
    }

    /** @return true if the click was ours. */
    public static boolean onMenuItem(final Activity activity, MenuItem item,
                                     com.microsoft.todos.tasksview.TasksViewFragment fragment, Object folder) {
        int id = id(activity, "action_clear_completed", "id");
        if (item == null || id == 0 || item.getItemId() != id) {
            return false;
        }
        if (!(folder instanceof pi.r2) || fragment == null || fragment.y == null) {
            return true;
        }
        new Thread(new Query(activity, fragment.y.x.b, ((pi.r2) folder).b()), TAG).start();
        return true;
    }

    // Named classes instead of nested anonymous ones: build-tools 28's d8 crashes on an anonymous class
    // inside an anonymous class.

    /** Background thread: read the ids, then ask on the UI thread. */
    private static final class Query implements Runnable {
        private final Activity activity;
        private final nj.j0 deleteTasks;
        private final String folderId;

        Query(Activity activity, nj.j0 deleteTasks, String folderId) {
            this.activity = activity;
            this.deleteTasks = deleteTasks;
            this.folderId = folderId;
        }

        @Override
        public void run() {
            HashSet<String> ids = new HashSet<>();
            try {
                gm.e rows = completedTasks(deleteTasks, folderId);
                for (int i = 0; i < rows.size(); i++) {
                    String localId = rows.b(i).i("_local_id");
                    if (localId != null) {
                        ids.add(localId);
                    }
                }
            } catch (RuntimeException e) {
                Log.e(TAG, "query failed", e);
            }
            activity.runOnUiThread(new Confirm(activity, deleteTasks, ids));
        }
    }

    /** UI thread: confirmation dialog (or "nothing to clear"). */
    private static final class Confirm implements Runnable {
        private final Activity activity;
        private final nj.j0 deleteTasks;
        private final HashSet<String> ids;

        Confirm(Activity activity, nj.j0 deleteTasks, HashSet<String> ids) {
            this.activity = activity;
            this.deleteTasks = deleteTasks;
            this.ids = ids;
        }

        @Override
        public void run() {
            confirm(activity, deleteTasks, ids);
        }
    }

    /** Local ids of the completed tasks in the list (FetchCompletedTasksCountUseCase's query, selecting ids). */
    private static gm.e completedTasks(nj.j0 deleteTasks, String folderId) {
        rm.f storage = (rm.f) ii.g0.c(deleteTasks.a, null, 1, null);
        return (gm.e) ((rm.e.d) storage.a().f("_local_id").a().i0(folderId).T0())
                .q().T0()
                .z0(Collections.singleton(com.microsoft.todos.common.datatype.v.Completed))
                .prepare().c(deleteTasks.b).c();
    }

    private static void confirm(Activity activity, final nj.j0 deleteTasks, final HashSet<String> ids) {
        if (activity.isFinishing()) {
            return;
        }
        if (ids.isEmpty()) {
            Toast.makeText(activity, str(activity, "clear_completed_none"), Toast.LENGTH_SHORT).show();
            return;
        }
        new AlertDialog.Builder(activity)
                .setTitle(str(activity, "clear_completed_title"))
                .setMessage(String.format(str(activity, "clear_completed_message"), ids.size()))
                .setPositiveButton(str(activity, "button_delete"), new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        deleteTasks.a(ids);
                    }
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }
}
