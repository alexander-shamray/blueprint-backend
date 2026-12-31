{{- /* What one service alone asks of this library is in a file of its own, `_<chart>.tpl`, which goes with the service
(tools/remove-service, ADR-451). A list below names, a chart a line, each part that defines
`commerce.<chart>.<the list's last word>`, and the tool takes the line with the file. A template on no list renders
nowhere, so smoke.sh holds the two together. */}}
{{- define "commerce.parts.config" -}}
catalog
exchange
notifications
ordering
payments
privacy
receipts
shipping
{{- end -}}

{{- define "commerce.parts.refusals" -}}
catalog
exchange
notifications
ordering
payments
privacy
receipts
shipping
{{- end -}}

{{- define "commerce.parts.env" -}}
exchange
notifications
ordering
payments
receipts
shipping
{{- end -}}

{{- define "commerce.parts.egress" -}}
catalog
exchange
notifications
ordering
payments
receipts
shipping
{{- end -}}

{{- define "commerce.parts.grantWithheld" -}}
exchange
{{- end -}}

{{- define "commerce.parts.jurisdictionTables" -}}
ordering
{{- end -}}

{{- define "commerce.parts.reloaded" -}}
ordering
{{- end -}}

{{- define "commerce.parts.volumes" -}}
ordering
{{- end -}}

{{- define "commerce.parts.volumeMounts" -}}
ordering
{{- end -}}

{{- /* The charts whose host presents a grant of its own, by a chart a line (§9.7, ADR-052, ADR-153, ADR-368). */}}
{{- define "commerce.grantHolders" -}}
web-bff
web-bff-assistant
exchange
notifications
shipping
{{- end -}}

{{- /* The charts whose host touches the object store (ADR-106): the BFF signs an upload, and the service that owns the
image attaches it. Not web-bff-assistant: under Assistant:Only its host registers no upload signer (ADR-223). */}}
{{- define "commerce.storeCharts" -}}
web-bff
catalog
{{- end -}}

{{- /* What each part on a list renders, a line break before each. Arguments: the list's last word and the chart's
context. */}}
{{- define "commerce.fromParts" -}}
{{- $hook := index . 0 -}}
{{- $context := index . 1 -}}
{{- range $part := splitList "\n" (include (printf "commerce.parts.%s" $hook) $context) | compact }}
{{- with include (printf "commerce.%s.%s" $part $hook) $context | trim }}
{{ . }}
{{- end }}
{{- end }}
{{- end -}}
