<#-- The number page of ADR-303: one field, and the way back to the password sign-in. -->
<#import "template.ftl" as layout>
<@layout.registrationLayout displayMessage=true; section>
  <#if section = "header">
    ${msg("phoneSignInTitle")}
  <#elseif section = "form">
    <form id="kc-phone-sign-in-number" class="${properties.kcFormClass!}" action="${url.loginAction}" method="post">
      <div class="${properties.kcFormGroupClass!}">
        <label for="phoneNumber" class="${properties.kcLabelClass!}">${msg("phoneSignInNumberLabel")}</label>
        <input id="phoneNumber" name="phoneNumber" type="tel" autocomplete="tel" autofocus
               class="${properties.kcInputClass!}" value="${phoneNumber!''}"/>
      </div>
      <div class="${properties.kcFormGroupClass!}">
        <input class="${properties.kcButtonClass!} ${properties.kcButtonPrimaryClass!} ${properties.kcButtonBlockClass!}"
               type="submit" name="send" value="${msg("phoneSignInSend")}"/>
      </div>
    </form>
    <form id="kc-phone-sign-in-password" action="${url.loginAction}" method="post">
      <input class="${properties.kcButtonClass!} ${properties.kcButtonDefaultClass!} ${properties.kcButtonBlockClass!}"
             type="submit" name="use-password" value="${msg("phoneSignInUsePassword")}"/>
    </form>
  </#if>
</@layout.registrationLayout>
