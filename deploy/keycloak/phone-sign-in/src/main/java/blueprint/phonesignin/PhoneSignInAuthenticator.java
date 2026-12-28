package blueprint.phonesignin;

import jakarta.ws.rs.core.Cookie;
import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.NewCookie;
import jakarta.ws.rs.core.Response;
import java.io.IOException;
import java.text.MessageFormat;
import java.time.Duration;
import java.time.Instant;
import java.util.List;
import java.util.Locale;
import java.util.Optional;
import java.util.Properties;
import java.util.Set;
import java.util.UUID;
import java.util.stream.Collectors;
import javax.crypto.SecretKey;
import javax.crypto.spec.SecretKeySpec;
import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.Authenticator;
import org.keycloak.crypto.Algorithm;
import org.keycloak.crypto.KeyUse;
import org.keycloak.crypto.KeyWrapper;
import org.keycloak.forms.login.LoginFormsProvider;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.models.SingleUseObjectProvider;
import org.keycloak.models.UserModel;
import org.keycloak.models.credential.PasswordCredentialModel;
import org.keycloak.models.utils.RoleUtils;
import org.keycloak.protocol.oidc.endpoints.AuthorizationEndpoint;
import org.keycloak.sessions.AuthenticationSessionModel;
import org.keycloak.theme.Theme;

/**
 * Sign-in by telephone number and one-time code (ADR-303): an alternative ahead of the forms in the browser flow,
 * shown only to a request carrying sign_in=phone and otherwise reported attempted, so the password sign-in is
 * reached exactly as before. It holds no password, issues no token and keeps no session: each is Keycloak's.
 */
final class PhoneSignInAuthenticator implements Authenticator {

    static final String NUMBER_ATTRIBUTE = "phoneNumber";
    static final String VERIFIED_ATTRIBUTE = "phoneNumberVerified";

    /** The epoch second the last proof lapses at, which the contact read compares with its own clock (ADR-408). */
    static final String VERIFIED_UNTIL_ATTRIBUTE = "phoneNumberVerifiedUntil";

    /** The request parameter, which Keycloak keeps as a client note of the authentication session. */
    static final String REQUEST_NOTE = AuthorizationEndpoint.LOGIN_SESSION_NOTE_ADDITIONAL_REQ_PARAMS_PREFIX + "sign_in";

    /** Kept by a browser that signed in, so that others cannot spend its owner's allowance (ADR-421). */
    static final String BROWSER_COOKIE = "PHONE_SIGN_IN_BROWSER";

    private static final String NUMBER_PAGE = "phone-sign-in-number.ftl";
    private static final String CODE_PAGE = "phone-sign-in-code.ftl";

    private static final String NOTE_NUMBER = "phone-sign-in.number";
    private static final String NOTE_HASH = "phone-sign-in.hash";
    private static final String NOTE_SALT = "phone-sign-in.salt";
    private static final String NOTE_EXPIRES = "phone-sign-in.expires";
    private static final String NOTE_ATTEMPTS = "phone-sign-in.attempts";
    private static final String NOTE_SENT = "phone-sign-in.sent";

    private final Settings settings;
    private final SmsSender sender;

    PhoneSignInAuthenticator(Settings settings, SmsSender sender) {
        this.settings = settings;
        this.sender = sender;
    }

    @Override
    public void authenticate(AuthenticationFlowContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        if (!settings.enabled() || !"phone".equals(auth.getClientNote(REQUEST_NOTE))) {
            context.attempted();
            return;
        }

        clear(auth);
        context.challenge(numberPage(context, null, null));
    }

    @Override
    public void action(AuthenticationFlowContext context) {
        MultivaluedMap<String, String> form = context.getHttpRequest().getDecodedFormParameters();
        AuthenticationSessionModel auth = context.getAuthenticationSession();

        if (form.containsKey("use-password")) {
            clear(auth);
            context.attempted();
        } else if (form.containsKey("resend")) {
            String number = auth.getAuthNote(NOTE_NUMBER);
            if (number == null)
                context.challenge(numberPage(context, null, null));
            else
                send(context, number);
        } else if (form.containsKey("code")) {
            verify(context, form.getFirst("code"));
        } else {
            String typed = form.getFirst(NUMBER_ATTRIBUTE);
            Optional<String> number = PhoneNumbers.normalise(typed);
            if (number.isEmpty())
                context.challenge(numberPage(context, typed, "phoneSignInInvalidNumber"));
            else if (!PhoneNumbers.inCountries(number.get(), settings.countryCodes()))
                context.challenge(numberPage(context, typed, "phoneSignInCountry"));
            else
                send(context, number.get());
        }
    }

    /** The send of ADR-303's flow: the interval, the counters, the draw, one PUT and the page it decides. */
    private void send(AuthenticationFlowContext context, String number) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        Instant now = Instant.now();

        String sent = auth.getAuthNote(NOTE_SENT);
        // Whatever number is typed: a session switching numbers would otherwise send again without waiting.
        if (sent != null && now.isBefore(Instant.ofEpochSecond(Long.parseLong(sent)).plus(settings.resendInterval()))) {
            String held = auth.getAuthNote(NOTE_NUMBER);
            context.challenge(held == null
                ? numberPage(context, number, "phoneSignInWait")
                : codePage(context, held, auth.getAuthNote(NOTE_HASH) == null, "phoneSignInWait"));
            return;
        }

        Limits limits;
        try {
            limits = limits(context);
        } catch (IllegalStateException e) {
            context.getEvent().detail("reason", "no realm HMAC key").error("phone_sign_in_unavailable");
            context.challenge(numberPage(context, number, "phoneSignInUnavailable"));
            return;
        }

        boolean known = limits.isKnownBrowser(browserProof(context), number, now);
        if (!limits.attemptsLeft(number, known, settings, now)) {
            context.getEvent().error("phone_sign_in_attempts_spent");
            failed(context, number, "phoneSignInAttemptsSpent", now);
            return;
        }

        if (!limits.admit(number, known, address(context), settings, now)) {
            context.getEvent().error("phone_sign_in_limited");
            failed(context, number, "phoneSignInLimited", now);
            return;
        }

        String code = Codes.draw(settings.codeLength());
        Instant expires = now.plus(settings.codeLifespan());

        SmsSender.Outcome outcome = sender.send(number, smsText(context, code), expires);
        switch (outcome) {
            case ACCEPTED -> {
                String salt = Codes.salt();
                auth.setAuthNote(NOTE_NUMBER, number);
                auth.setAuthNote(NOTE_SALT, salt);
                auth.setAuthNote(NOTE_HASH, Codes.hash(code, salt));
                auth.setAuthNote(NOTE_EXPIRES, Long.toString(expires.getEpochSecond()));
                auth.setAuthNote(NOTE_ATTEMPTS, "0");
                auth.setAuthNote(NOTE_SENT, Long.toString(now.getEpochSecond()));
                context.challenge(codePage(context, number, false, null));
            }
            case REFUSED -> failed(context, number, "phoneSignInUndeliverable", now);
            case KEY_REFUSED -> {
                context.getEvent().detail("reason", "sms-api-key refused").error("phone_sign_in_unavailable");
                failed(context, number, "phoneSignInUnavailable", now);
            }
            case UNAVAILABLE -> failed(context, number, "phoneSignInUnavailable", now);
        }
    }

    /** A failed resend keeps a code still inside its lifespan, on its page (ADR-303's note of 2026-12-10). */
    private static void failed(AuthenticationFlowContext context, String number, String error, Instant now) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        if (holdsLiveCode(auth.getAuthNote(NOTE_NUMBER), auth.getAuthNote(NOTE_HASH), auth.getAuthNote(NOTE_EXPIRES),
                number, now)) {
            context.challenge(codePage(context, number, false, error));
            return;
        }

        clear(auth);
        context.challenge(numberPage(context, number, error));
    }

    /** True while the session holds an unvoided code for this number whose expiry, as verify reads it, is ahead. */
    static boolean holdsLiveCode(String held, String hash, String expires, String number, Instant now) {
        return number.equals(held) && hash != null && expires != null && now.getEpochSecond() < Long.parseLong(expires);
    }

    private void verify(AuthenticationFlowContext context, String typed) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        String number = auth.getAuthNote(NOTE_NUMBER);
        String hash = auth.getAuthNote(NOTE_HASH);

        if (number == null) {
            context.challenge(numberPage(context, null, null));
            return;
        }

        if (hash == null) {
            context.challenge(codePage(context, number, true, "phoneSignInVoided"));
            return;
        }

        Instant now = Instant.now();
        long left = Long.parseLong(auth.getAuthNote(NOTE_EXPIRES)) - now.getEpochSecond();
        if (left <= 0) {
            voidCode(auth);
            context.challenge(codePage(context, number, true, "phoneSignInExpired"));
            return;
        }

        Limits limits = limits(context);
        if (!limits.takeAttempt(auth.getAuthNote(NOTE_SALT), settings.codeAttempts(), left)) {
            voidCode(auth);
            context.challenge(codePage(context, number, true, "phoneSignInVoided"));
            return;
        }

        // After the code's own limit, so a voided code typed again spends nothing of the number's day.
        boolean known = limits.isKnownBrowser(browserProof(context), number, now);
        if (!limits.takeNumberAttempt(number, known, settings, now)) {
            context.getEvent().error("phone_sign_in_attempts_spent");
            voidCode(auth);
            context.challenge(codePage(context, number, true, "phoneSignInAttemptsSpent"));
            return;
        }

        if (!Codes.matches(typed, auth.getAuthNote(NOTE_SALT), hash)) {
            int attempts = Integer.parseInt(auth.getAuthNote(NOTE_ATTEMPTS)) + 1;
            auth.setAuthNote(NOTE_ATTEMPTS, Integer.toString(attempts));
            context.getEvent().error("invalid_phone_sign_in_code");

            if (attempts >= settings.codeAttempts()) {
                voidCode(auth);
                context.challenge(codePage(context, number, true, "phoneSignInVoided"));
            } else {
                context.challenge(codePage(context, number, false, "phoneSignInWrongCode"));
            }

            return;
        }

        signIn(context, number);
    }

    /** ADR-303's table of who holds the number, asked only once the code has proved the number is the caller's. */
    private void signIn(AuthenticationFlowContext context, String number) {
        KeycloakSession session = context.getSession();
        RealmModel realm = context.getRealm();
        Instant now = Instant.now();

        List<UserModel> holders = session.users()
            .searchForUserByUserAttributeStream(realm, NUMBER_ATTRIBUTE, number)
            .limit(2)
            .toList();

        if (holders.size() > 1) {
            context.getEvent().error("phone_number_not_unique");
            context.challenge(numberPage(context, number, "phoneSignInAmbiguous"));
            return;
        }

        UserModel user;
        if (holders.size() == 1) {
            user = holders.get(0);
            if (!"true".equals(user.getFirstAttribute(VERIFIED_ATTRIBUTE))) {
                context.getEvent().user(user).error("phone_number_unverified");
                context.challenge(numberPage(context, number, "phoneSignInUnverified"));
                return;
            }

            // The code proves who holds the number now, not that they are who proved it before (ADR-408).
            if (!proofHolds(user.getFirstAttribute(VERIFIED_UNTIL_ATTRIBUTE), user.getCreatedTimestamp(),
                    settings.proofLifespan(), now)) {
                context.getEvent().user(user).error("phone_number_proof_lapsed");
                context.challenge(numberPage(context, number, "phoneSignInLapsed"));
                return;
            }

            // A code by SMS must not stand in for a factor the holder chose beside their password (ADR-303).
            if (user.credentialManager().getStoredCredentialsStream()
                    .anyMatch(credential -> isSecondFactor(credential.getType()))) {
                context.getEvent().user(user).error("phone_sign_in_second_factor");
                context.challenge(numberPage(context, number, "phoneSignInSecondFactor"));
                return;
            }

            // Whoever holds a number, its carrier included, must not hold a role the shop gave a person (ADR-421).
            if (holdsRoleBeyond(ids(RoleUtils.getDeepUserRoleMappings(user)),
                    ids(RoleUtils.expandCompositeRoles(Set.of(realm.getDefaultRole()))))) {
                context.getEvent().user(user).error("phone_sign_in_role_holder");
                context.challenge(numberPage(context, number, "phoneSignInRoleHolder"));
                return;
            }
        } else {
            if (!limits(context).lockCreation(number)) {
                context.challenge(codePage(context, number, false, "phoneSignInBusy"));
                return;
            }

            // Never the number: a username travels in tokens as preferred_username and in Keycloak's own logs.
            user = session.users().addUser(realm, "phone-" + UUID.randomUUID());
            user.setEnabled(true);
            user.setSingleAttribute(NUMBER_ATTRIBUTE, number);
            user.setSingleAttribute(VERIFIED_ATTRIBUTE, "true");
            context.getEvent().detail("phone_sign_in", "account made");
        }

        clear(context.getAuthenticationSession());
        context.getEvent().detail("auth_method", "phone-sign-in");
        // A disabled holder is refused by Keycloak itself once the user is set, as any sign-in is.
        context.setUser(user);
        // After that refusal, so only a sign-in that happened moves the date.
        user.setSingleAttribute(VERIFIED_UNTIL_ATTRIBUTE, lapsesAt(now, settings.proofLifespan()));
        keepBrowserProof(context, limits(context).browserProof(number, now.plus(settings.proofLifespan())));
        context.success();
    }

    /** An account with no date counts from the day it was made (ADR-408); a date that is no number has lapsed. */
    static boolean proofHolds(String until, Long createdMillis, Duration lifespan, Instant now) {
        if (until == null)
            return createdMillis != null && now.isBefore(Instant.ofEpochMilli(createdMillis).plus(lifespan));

        try {
            return now.getEpochSecond() < Long.parseLong(until);
        } catch (NumberFormatException e) {
            return false;
        }
    }

    static String lapsesAt(Instant proved, Duration lifespan) {
        return Long.toString(proved.plus(lifespan).getEpochSecond());
    }

    private Limits limits(AuthenticationFlowContext context) {
        KeyWrapper key = context.getSession().keys().getActiveKey(context.getRealm(), KeyUse.SIG, Algorithm.HS512);
        if (key == null || key.getSecretKey() == null)
            throw new IllegalStateException("The realm holds no active HS512 key.");

        SecretKey mac = new SecretKeySpec(key.getSecretKey().getEncoded(), "HmacSHA256");
        SingleUseObjectProvider objects = context.getSession().singleUseObjects();

        return new Limits(new Limits.Store() {
            @Override
            public boolean contains(String k) {
                return objects.contains(k);
            }

            @Override
            public boolean putIfAbsent(String k, long lifespanSeconds) {
                return objects.putIfAbsent(k, lifespanSeconds);
            }
        }, mac, context.getRealm().getId());
    }

    private static String browserProof(AuthenticationFlowContext context) {
        Cookie cookie = context.getHttpRequest().getHttpHeaders().getCookies().get(BROWSER_COOKIE);

        return cookie == null ? null : cookie.getValue();
    }

    /** Secure always, as Keycloak's own cookies are; a browser treats localhost as a secure address. */
    private void keepBrowserProof(AuthenticationFlowContext context, String proof) {
        String path = context.getUriInfo().getBaseUriBuilder()
            .path("realms")
            .path(context.getRealm().getName())
            .path("/")
            .build()
            .getRawPath();

        context.getSession().getContext().getHttpResponse().setCookieIfAbsent(new NewCookie.Builder(BROWSER_COOKIE)
            .value(proof)
            .path(path)
            .maxAge(Math.toIntExact(settings.proofLifespan().toSeconds()))
            .secure(true)
            .httpOnly(true)
            .sameSite(NewCookie.SameSite.LAX)
            .build());
    }

    private static Set<String> ids(Set<RoleModel> roles) {
        return roles.stream().map(RoleModel::getId).collect(Collectors.toSet());
    }

    /** True for a role, granted directly, by a group or inside another, that no new account is given. */
    static boolean holdsRoleBeyond(Set<String> held, Set<String> defaults) {
        return !defaults.containsAll(held);
    }

    private static String address(AuthenticationFlowContext context) {
        String address = context.getConnection().getRemoteAddr();

        return address == null ? "" : address;
    }

    private String smsText(AuthenticationFlowContext context, String code) {
        KeycloakSession session = context.getSession();
        Locale locale = session.getContext().resolveLocale(null);
        String pattern = null;
        try {
            Properties messages = session.theme().getTheme(Theme.Type.LOGIN).getEnhancedMessages(context.getRealm(), locale);
            pattern = messages.getProperty("phoneSignInSms");
        } catch (IOException e) {
            // The bundle's English below.
        }

        if (pattern == null)
            pattern = "{0} is your sign-in code for the shop. Nobody from the shop will ever ask you for it.";

        return MessageFormat.format(pattern, code);
    }

    /** The number page, with the message keyed by error where there is one; it never says who holds a number. */
    private static Response numberPage(AuthenticationFlowContext context, String number, String error) {
        LoginFormsProvider form = context.form().setAttribute(NUMBER_ATTRIBUTE, number == null ? "" : number);
        if (error != null)
            form.setError(error);

        return form.createForm(NUMBER_PAGE);
    }

    /** The code page; a voided code leaves only the links to a new code and to the password sign-in. */
    private static Response codePage(AuthenticationFlowContext context, String number, boolean voided, String error) {
        LoginFormsProvider form = context.form()
            .setAttribute(NUMBER_ATTRIBUTE, number)
            .setAttribute("codeVoided", voided);
        if (error != null)
            form.setError(error);

        return form.createForm(CODE_PAGE);
    }

    private static void voidCode(AuthenticationSessionModel auth) {
        auth.removeAuthNote(NOTE_HASH);
        auth.removeAuthNote(NOTE_SALT);
        auth.removeAuthNote(NOTE_EXPIRES);
        auth.removeAuthNote(NOTE_ATTEMPTS);
    }

    /** Leaves the last send's time, so neither a reload of the step nor the password link restarts the interval. */
    private static void clear(AuthenticationSessionModel auth) {
        voidCode(auth);
        auth.removeAuthNote(NOTE_NUMBER);
    }

    @Override
    public boolean requiresUser() {
        return false;
    }

    @Override
    public boolean configuredFor(KeycloakSession session, RealmModel realm, UserModel user) {
        return true;
    }

    @Override
    public void setRequiredActions(KeycloakSession session, RealmModel realm, UserModel user) {
    }

    @Override
    public void close() {
    }

    /** A credential the holder chose beside the password, which a history policy also stores as credentials. */
    static boolean isSecondFactor(String type) {
        return !PasswordCredentialModel.TYPE.equals(type) && !PasswordCredentialModel.PASSWORD_HISTORY.equals(type);
    }
}
