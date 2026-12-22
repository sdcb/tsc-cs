export interface Item {
    name: string;
    count: number;
    values: readonly number[];
}

export const value: Item = { name: "hello", count: 1, values: [1, 2, 3] };

export function add(a: number, b: number): number {
    return a + b;
}
