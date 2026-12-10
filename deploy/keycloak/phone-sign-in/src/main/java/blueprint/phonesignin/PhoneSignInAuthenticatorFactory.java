package blueprint.phonesignin;

import java.util.List;
import org.keycloak.Config;
import org.keycloak.authentication.Authenticator;
import org.keycloak.authentication.AuthenticatorFactory;
import org.keycloak.common.util.Environment;
import org.keycloak.models.AuthenticationExecutionModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.provider.ProviderConfigProperty;

/**
 * The authenticator's factory, whose id is the provider's name on Keycloak's command line
 * (--spi-authenticator--phone-sign-in--&lt;option&gt;). Its options are read once, at init, so a half-named
 * provider stops Keycloak at startup (ADR-303).
 */
public final class PhoneSignInAuthenticatorFactory implements AuthenticatorFactory {

    public static final String ID = "phone-sign-in";

    private static final AuthenticationExecutionModel.Requirement[] REQUIREMENTS = {
        AuthenticationExecutionModel.Requirement.ALTERNATIVE,
        AuthenticationExecutionModel.Requirement.DISABLED
    };

    private Settings settings;
    private SmsSender sender;

    @Override
    public void init(Config.Scope config) {
        settings = Settings.read(config::get, Environment.isDevMode());
        sender = settings.enabled()
            ? new SmsSender(settings.smsBaseUrl(), settings.smsApiKey(), settings.smsTimeout())
            : null;
    }

    @Override
    public Authenticator create(KeycloakSession session) {
        return new PhoneSignInAuthenticator(settings, sender);
    }

    @Override
    public String getId() {
        return ID;
    }

    @Override
    public String getDisplayType() {
        return "Phone sign-in";
    }

    @Override
    public String getHelpText() {
        return "Signs in by a telephone number and a code sent by SMS, for a request carrying sign_in=phone.";
    }

    @Override
    public String getReferenceCategory() {
        return null;
    }

    @Override
    public boolean isConfigurable() {
        return false;
    }

    @Override
    public AuthenticationExecutionModel.Requirement[] getRequirementChoices() {
        return REQUIREMENTS.clone();
    }

    @Override
    public boolean isUserSetupAllowed() {
        return false;
    }

    @Override
    public List<ProviderConfigProperty> getConfigProperties() {
        return List.of();
    }

    @Override
    public void postInit(KeycloakSessionFactory factory) {
    }

    @Override
    public void close() {
    }
}
