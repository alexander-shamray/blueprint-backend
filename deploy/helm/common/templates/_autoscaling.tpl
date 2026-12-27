{{- /* Not on the canary release: its served weight is the replica ratio, so an
autoscaler on either track would move the blast radius under the analysis
judging it. The rollout still sets `autoscaling.enabled=false` on the canary,
because that value also decides whether the Deployment renders `replicas`. */}}
{{- define "commerce.hpa" -}}
{{- if and .Values.autoscaling.enabled (not .Values.canary.enabled) (not (include "commerce.suspended" .)) -}}
apiVersion: autoscaling/v2
kind: HorizontalPodAutoscaler
metadata:
  name: {{ include "commerce.name" . }}
  labels:
    {{- include "commerce.labels" . | nindent 4 }}
spec:
  scaleTargetRef:
    apiVersion: apps/v1
    kind: Deployment
    name: {{ include "commerce.name" . }}
  minReplicas: {{ .Values.autoscaling.minReplicas }}
  maxReplicas: {{ .Values.autoscaling.maxReplicas }}
  metrics:
    {{- /* Utilisation is a percentage of the CPU request (§15.3). */}}
    - type: Resource
      resource:
        name: cpu
        target:
          type: Utilization
          averageUtilization: {{ .Values.autoscaling.targetCPUUtilizationPercentage }}
{{- end -}}
{{- end -}}

{{- /* Stable-only, because a canary's budget would take the same name. Its
selector matches both tracks, so it protects the canary's pods too but bounds
only the total, not the canary's weight during §15.5's ladder: ADR-022 records
that residual. A budget that keeps every replica admits no eviction, so a node
drain waits on it for ever, and the render refuses one. A percentage rounds up,
as the controller rounds it. */}}
{{- define "commerce.pdb" -}}
{{- if and .Values.podDisruptionBudget.enabled (not .Values.canary.enabled) (not (include "commerce.suspended" .)) -}}
{{- /* First, so a Recreate release hears why it holds no budget at all. */}}
{{- $_ := include "commerce.strategy" . -}}
{{- $replicas := ternary .Values.autoscaling.minReplicas .Values.replicaCount (.Values.autoscaling.enabled | default false) | int -}}
{{- $kept := .Values.podDisruptionBudget.minAvailable | toString -}}
{{- if not (regexMatch "^([0-9]+|[0-9]{1,2}%|100%)$" $kept) -}}
{{- fail (printf "podDisruptionBudget.minAvailable is %q, which is neither a number of pods nor a percentage up to 100%%." $kept) -}}
{{- end -}}
{{- $pods := int $kept -}}
{{- if hasSuffix "%" $kept -}}
{{- $pods = div (add (mul (trimSuffix "%" $kept | int) $replicas) 99) 100 -}}
{{- end -}}
{{- if ge (int $pods) $replicas -}}
{{- fail (printf "podDisruptionBudget.minAvailable is %s and this release runs %d replica(s) at its fewest, so no pod could ever be evicted and a node drain would wait for ever. Lower minAvailable, or set podDisruptionBudget.enabled=false." $kept $replicas) -}}
{{- end -}}
apiVersion: policy/v1
kind: PodDisruptionBudget
metadata:
  name: {{ include "commerce.name" . }}
  labels:
    {{- include "commerce.labels" . | nindent 4 }}
spec:
  minAvailable: {{ .Values.podDisruptionBudget.minAvailable }}
  selector:
    matchLabels:
      {{- include "commerce.selectorLabels" . | nindent 6 }}
{{- end -}}
{{- end -}}
