import { pageWindow, useNeoText } from "@neo/react";
import type { ReactNode } from "react";
import {
  ActivityIndicator,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  type TextInputProps,
  View,
} from "react-native";
import { buttonRadius, colors, radius } from "./theme";

export interface FieldProps extends TextInputProps {
  label: string;
  /** 서버 검증 오류 — `errors.field("heroName")` */
  error?: string;
}

/** 라벨 + 입력 + 오류 문구. 웹의 @neo/react/web Field 와 같은 역할. */
export function Field({ label, error, style, ...props }: FieldProps) {
  return (
    <View style={styles.field}>
      <Text style={styles.label}>{label}</Text>
      <TextInput
        accessibilityLabel={label}
        placeholderTextColor={colors.muted}
        {...props}
        style={[styles.input, error ? styles.inputError : null, style]}
      />
      {error ? <Text style={styles.error}>{error}</Text> : null}
    </View>
  );
}

export type ButtonVariant = "primary" | "secondary" | "ghost" | "danger";

export interface ButtonProps {
  title: string;
  onPress: () => void;
  disabled?: boolean;
  variant?: ButtonVariant;
}

export function Button({ title, onPress, disabled, variant = "primary" }: ButtonProps) {
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityState={{ disabled: !!disabled }}
      onPress={onPress}
      disabled={disabled}
      style={({ pressed }) => [
        styles.button,
        buttonStyles[variant],
        (pressed || disabled) && styles.dim,
      ]}
    >
      <Text style={[styles.buttonText, buttonTextStyles[variant]]}>{title}</Text>
    </Pressable>
  );
}

/** 입력과 상관없는 오류 한 줄 (빈 값이면 그리지 않는다). */
export function ErrorText({ children }: { children?: ReactNode }) {
  return children ? <Text style={styles.error}>{children}</Text> : null;
}

export type AlertTone = "danger" | "warning" | "success" | "info";

export interface AlertProps {
  /** 비어 있으면 그리지 않는다 — `<Alert message={errors.message} />` 를 늘 둬도 된다. */
  message?: string;
  tone?: AlertTone;
  onDismiss?: () => void;
}

const toneColor: Record<AlertTone, string> = {
  danger: colors.danger,
  warning: colors.warning,
  success: colors.success,
  info: colors.text,
};

/** 오류·알림 상자. Blazor ResultAlert, 웹 @neo/react/web Alert 에 해당. */
export function Alert({ message, tone = "danger", onDismiss }: AlertProps) {
  const t = useNeoText();
  if (!message) return null;
  const color = toneColor[tone];
  return (
    <View
      accessibilityRole="alert"
      style={[styles.alert, { borderColor: tone === "info" ? colors.border : color }]}
    >
      <Text style={[styles.alertText, { color }]}>{message}</Text>
      {onDismiss ? (
        <Pressable
          accessibilityRole="button"
          accessibilityLabel={t("neo.ui.close")}
          onPress={onDismiss}
          hitSlop={8}
        >
          <Text style={styles.close}>×</Text>
        </Pressable>
      ) : null}
    </View>
  );
}

/** 불러오는 중 표시. */
export function Loading({ label }: { label?: string }) {
  const t = useNeoText();
  return (
    <View style={styles.loading} accessibilityLabel={label ?? t("neo.ui.loading")}>
      <ActivityIndicator color={colors.primary} />
      {label ? <Text style={styles.muted}>{label}</Text> : null}
    </View>
  );
}

export interface PagerProps {
  page: number;
  totalPages: number;
  onPageChange: (page: number) => void;
  /** 보여 줄 쪽 번호 수. 휴대폰 폭을 생각해 기본 3. */
  window?: number;
}

/** 쪽 이동. 쪽이 하나뿐이면 그리지 않는다 (웹·Blazor Pager 와 같은 계산). */
export function Pager({ page, totalPages, onPageChange, window = 3 }: PagerProps) {
  const t = useNeoText();
  if (totalPages <= 1) return null;
  const go = (target: number) => {
    if (target >= 1 && target <= totalPages && target !== page) onPageChange(target);
  };
  return (
    <View style={styles.pager}>
      <Button
        title={t("neo.ui.previous")}
        variant="secondary"
        disabled={page <= 1}
        onPress={() => go(page - 1)}
      />
      {pageWindow(page, totalPages, window).map((p) => (
        <Button
          key={p}
          title={String(p)}
          variant={p === page ? "primary" : "ghost"}
          onPress={() => go(p)}
        />
      ))}
      <Button
        title={t("neo.ui.next")}
        variant="secondary"
        disabled={page >= totalPages}
        onPress={() => go(page + 1)}
      />
    </View>
  );
}

const buttonStyles = StyleSheet.create({
  primary: { backgroundColor: colors.primary },
  secondary: { backgroundColor: colors.surface, borderWidth: 1, borderColor: colors.border },
  ghost: { backgroundColor: "transparent" },
  danger: { backgroundColor: colors.danger },
});

const buttonTextStyles = StyleSheet.create({
  primary: { color: colors.onPrimary },
  secondary: { color: colors.text },
  ghost: { color: colors.muted },
  danger: { color: colors.onDanger },
});

const styles = StyleSheet.create({
  field: { gap: 4 },
  label: { fontSize: 14, fontWeight: "600", color: colors.text },
  input: {
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: radius,
    paddingHorizontal: 12,
    paddingVertical: 10,
    fontSize: 15,
    backgroundColor: colors.surface,
    color: colors.text,
  },
  inputError: { borderColor: colors.danger },
  error: { color: colors.danger, fontSize: 13 },
  button: {
    borderRadius: buttonRadius,
    paddingVertical: 12,
    paddingHorizontal: 16,
    alignItems: "center",
  },
  dim: { opacity: 0.6 },
  buttonText: { fontWeight: "600", fontSize: 15 },
  alert: {
    flexDirection: "row",
    alignItems: "flex-start",
    gap: 12,
    borderWidth: 1,
    borderRadius: radius,
    backgroundColor: colors.surface,
    paddingHorizontal: 12,
    paddingVertical: 10,
  },
  alertText: { flex: 1, fontSize: 14 },
  close: { color: colors.muted, fontSize: 18, lineHeight: 18 },
  loading: { alignItems: "center", gap: 8, paddingVertical: 16 },
  muted: { color: colors.muted, fontSize: 13 },
  pager: { flexDirection: "row", justifyContent: "center", alignItems: "center", gap: 4 },
});
