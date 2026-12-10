<#-- The code page of ADR-302: the code, a new one, and the way back to the password sign-in. -->
<#import "template.ftl" as layout>
<@layout.registrationLayout displayMessage=true; section>
  <#if section = "header">
    ${msg("phoneSignInTitle")}
  <#elseif section = "form">
    <#if !(codeVoided!false)>
      <form id="kc-phone-sign-in-code" class="${properties.kcFormClass!}" action="${url.loginAction}" method="post">
        <div class="${properties.kcFormGroupClass!}">
          <label for="code" class="${properties.kcLabelClass!}">${msg("phoneSignInCodeLabel", phoneNumber!'')}</label>
          <input id="code" name="code" type="text" inputmode="numeric" autocomplete="one-time-code" autofocus
                 class="${properties.kcInputClass!}"/>
        </div>
        <div class="${properties.kcFormGroupClass!}">
          <input class="${properties.kcButtonClass!} ${properties.kcButtonPrimaryClass!} ${properties.kcButtonBlockClass!}"
                 type="submit" name="submit-code" value="${msg("phoneSignInSubmit")}"/>
        </div>
      </form>
    </#if>
    <form id="kc-phone-sign-in-resend" action="${url.loginAction}" method="post">
      <input class="${properties.kcButtonClass!} ${properties.kcButtonDefaultClass!} ${properties.kcButtonBlockClass!}"
             type="submit" name="resend" value="${msg("phoneSignInResend")}"/>
    </form>
    <form id="kc-phone-sign-in-password" action="${url.loginAction}" method="post">
      <input class="${properties.kcButtonClass!} ${properties.kcButtonDefaultClass!} ${properties.kcButtonBlockClass!}"
             type="submit" name="use-password" value="${msg("phoneSignInUsePassword")}"/>
    </form>
  </#if>
</@layout.registrationLayout>
