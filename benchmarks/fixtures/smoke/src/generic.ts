export type Flatten<T> = T extends readonly (infer U)[] ? Flatten<U> : T;
export type Values<T> = { [K in keyof T]: { key: K; value: Flatten<T[K]> } }[keyof T];
export type Model = Values<{ a: number[]; b: string[][]; c: { x: boolean } }>;
