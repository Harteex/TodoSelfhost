package rm;

/** select builder: one method per column, argument = result alias */
public interface e {
    e f(String localIdAlias);

    d a();

    /** where builder */
    interface d extends gm.n<d> {
        d i0(String folderLocalId);

        d q();

        d z0(java.util.Set<? extends com.microsoft.todos.common.datatype.v> statuses);

        gm.j prepare();
    }
}
