package yu;

/** OkHttp Interceptor */
public interface w {
    e0 a(a chain) throws java.io.IOException;

    /** Interceptor.Chain */
    interface a {
        /** proceed */
        e0 a(c0 request) throws java.io.IOException;

        /** request */
        c0 request();
    }
}
