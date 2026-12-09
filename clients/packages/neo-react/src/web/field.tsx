import type {
  InputHTMLAttributes,
  ReactNode,
  SelectHTMLAttributes,
  TextareaHTMLAttributes,
} from "react";

/** 입력 요소 공통 모양. aria-invalid 이면 빨간 테두리. 직접 만든 입력에도 쓸 수 있다. */
export const controlClass =
  "w-full rounded-neo border border-line bg-surface px-3 py-2 text-sm outline-none focus:border-primary aria-[invalid=true]:border-danger";

export interface FieldProps {
  label: ReactNode;
  /** 서버 검증 오류 — `errors.field("heroName")` */
  error?: string;
  /** 라벨 아래 작은 안내 문구. */
  hint?: ReactNode;
  children: ReactNode;
}

/**
 * 라벨 + 입력 + 오류 문구. Blazor 의 &lt;label&gt; + InputText + ValidationMessage 묶음에 해당한다.
 * <code>
 * <Field label={t("app.hero.name")} error={errors.field("heroName")}>
 *   <TextInput value={name} onChange={...} invalid={!!errors.field("heroName")} />
 * </Field>
 * </code>
 */
export function Field({ label, error, hint, children }: FieldProps) {
  return (
    // biome-ignore lint/a11y/noLabelWithoutControl: 입력 요소는 children 으로 label 안에 들어온다.
    <label className="block space-y-1">
      <span className="text-sm font-medium">{label}</span>
      {hint && <span className="block text-xs text-muted">{hint}</span>}
      {children}
      {error && <span className="block text-sm text-danger">{error}</span>}
    </label>
  );
}

type Invalid = { invalid?: boolean };

export function TextInput({
  invalid,
  className,
  ...props
}: InputHTMLAttributes<HTMLInputElement> & Invalid) {
  return (
    <input
      {...props}
      aria-invalid={invalid || undefined}
      className={`${controlClass} ${className ?? ""}`.trim()}
    />
  );
}

export function Select({
  invalid,
  className,
  ...props
}: SelectHTMLAttributes<HTMLSelectElement> & Invalid) {
  return (
    <select
      {...props}
      aria-invalid={invalid || undefined}
      className={`${controlClass} ${className ?? ""}`.trim()}
    />
  );
}

export function TextArea({
  invalid,
  className,
  ...props
}: TextareaHTMLAttributes<HTMLTextAreaElement> & Invalid) {
  return (
    <textarea
      {...props}
      aria-invalid={invalid || undefined}
      className={`${controlClass} ${className ?? ""}`.trim()}
    />
  );
}
