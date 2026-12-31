{{- /* Removed with: Exchange */}}

{{- define "commerce.exchange.config" -}}
{{- if (.Values.erp).baseUrl }}
{{- /* ADR-368's exchange. Naming the connector is what switches it on, and the host then requires the seller, the key
and both owners. HTTPS to the connector unconditionally, as `commerce.requireUrl` argues. */}}
{{- $erp := .Values.erp }}
{{- $seller := include "commerce.require" (list $erp.seller "erp.seller is required while erp.baseUrl names an ERP: every imported product is some seller's (ADR-362).") }}
{{- if or (not (regexMatch "^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$" $seller)) (regexMatch "^[0-]+$" $seller) }}
{{- fail (printf "erp.seller is %q, which is not a seller's id: a GUID, and not the empty one. The host refuses to start on it (ADR-368)." $seller) }}
{{- end }}
Exchange__Mode: "Http"
Exchange__BaseUrl: {{ include "commerce.requireUrl" (list $erp.baseUrl "erp.baseUrl names the connector the key and every packed sale are sent to.") | quote }}
Exchange__Seller: {{ $seller | quote }}
Exchange__Catalog__BaseUrl: {{ include "commerce.requirePeerUrl" (list $erp.catalogBaseUrl "erp.catalogBaseUrl" "erp.catalogBaseUrl is required while erp.baseUrl names an ERP: Catalog takes its products and prices (ADR-368).") | quote }}
Exchange__Inventory__BaseUrl: {{ include "commerce.requirePeerUrl" (list $erp.inventoryBaseUrl "erp.inventoryBaseUrl" "erp.inventoryBaseUrl is required while erp.baseUrl names an ERP: Inventory takes its figures (ADR-368).") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.exchange.refusals" -}}
{{- if and .Values.erp (ne .Chart.Name "exchange") }}
{{- fail (printf "erp is set on the %s chart, and only exchange calls an ERP (ADR-368). This would mount the connector's key into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (.Values.erp).seller (not (.Values.erp).baseUrl) }}
{{- fail "erp.seller is set and erp.baseUrl is empty. With no address the exchange is off, and a host that is off discards every sale packed meanwhile (ADR-370). Clear both where the deployment has no ERP." }}
{{- end }}
{{- end -}}

{{- /* This host presents a grant only where its deployment names an ERP (ADR-368). */}}
{{- define "commerce.exchange.grantWithheld" -}}
{{- if and (eq .Chart.Name "exchange") (not (.Values.erp).baseUrl) }}true{{ end -}}
{{- end -}}

{{- define "commerce.exchange.env" -}}
{{- if (.Values.erp).baseUrl }}
- name: Exchange__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.erp.apiKeySecretRef).name "erp.apiKeySecretRef.name is required while erp.baseUrl names an ERP. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.erp.apiKeySecretRef).key "erp.apiKeySecretRef.key is required while erp.baseUrl names an ERP.") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.exchange.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- if (.Values.erp).baseUrl }}
{{ include "commerce.networkPolicyEgress" (list ($np.erp).to "erp.to" "erp.baseUrl names the ERP's connector this host calls (ADR-368)." (($np.erp).port | default (include "commerce.urlPort" .Values.erp.baseUrl))) }}
{{- end }}
{{- end -}}
