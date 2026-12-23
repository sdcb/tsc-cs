using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class StandardDecoratorWaveTests
{
    private const string Source = """
        declare var dec: any;
        
        @dec
        @dec
        class C {
            @dec
            @dec
            method() {}
        
            @dec
            @dec
            get x() { return 1; }
        
            @dec
            @dec
            set x(value: number) { }
        
            @dec
            @dec
            y = 1;
        
            @dec
            @dec
            accessor z = 1;
        
            @dec
            @dec
            static #method() {}
        
            @dec
            @dec
            static get #x() { return 1; }
        
            @dec
            @dec
            static set #x(value: number) { }
        
            @dec
            @dec
            static #y = 1;
        
            @dec
            @dec
            static accessor #z = 1;
        }
        """;

    private const string EsNextJavaScript = """
        "use strict";
        @dec
        @dec
        class C {
            @dec
            @dec
            method() { }
            @dec
            @dec
            get x() { return 1; }
            @dec
            @dec
            set x(value) { }
            @dec
            @dec
            y = 1;
            @dec
            @dec
            accessor z = 1;
            @dec
            @dec
            static #method() { }
            @dec
            @dec
            static get #x() { return 1; }
            @dec
            @dec
            static set #x(value) { }
            @dec
            @dec
            static #y = 1;
            @dec
            @dec
            static accessor #z = 1;
        }
        //# sourceMappingURL=esDecorators-classDeclaration-sourceMap.js.map
        """;

    private const string EsNextMap = """
        {"version":3,"file":"esDecorators-classDeclaration-sourceMap.js","sourceRoot":"","sources":["esDecorators-classDeclaration-sourceMap.ts"],"names":[],"mappings":";AAEA,CAAC,GAAG;AACJ,CAAC,GAAG;MACE,CAAC;IACH,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,MAAM,KAAI,CAAC;IAEX,CAAC,GAAG;IACJ,CAAC,GAAG;QACA,CAAC,KAAK,OAAO,CAAC,CAAC,CAAC,CAAC;IAErB,CAAC,GAAG;IACJ,CAAC,GAAG;QACA,CAAC,CAAC,KAAa,IAAI,CAAC;IAExB,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,CAAC,GAAG,CAAC,CAAC;IAEN,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,QAAQ,CAAC,CAAC,GAAG,CAAC,CAAC;IAEf,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,MAAM,CAAC,OAAO,KAAI,CAAC;IAEnB,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,MAAM,KAAK,EAAE,KAAK,OAAO,CAAC,CAAC,CAAC,CAAC;IAE7B,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,MAAM,KAAK,EAAE,CAAC,KAAa,IAAI,CAAC;IAEhC,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,MAAM,CAAC,EAAE,GAAG,CAAC,CAAC;IAEd,CAAC,GAAG;IACJ,CAAC,GAAG;IACJ,MAAM,CAAC,QAAQ,CAAC,EAAE,GAAG,CAAC,CAAC;CAC1B"}
        """;

    private const string Es2022JavaScript = """
        "use strict";
        var __runInitializers = (this && this.__runInitializers) || function (thisArg, initializers, value) {
            var useValue = arguments.length > 2;
            for (var i = 0; i < initializers.length; i++) {
                value = useValue ? initializers[i].call(thisArg, value) : initializers[i].call(thisArg);
            }
            return useValue ? value : void 0;
        };
        var __esDecorate = (this && this.__esDecorate) || function (ctor, descriptorIn, decorators, contextIn, initializers, extraInitializers) {
            function accept(f) { if (f !== void 0 && typeof f !== "function") throw new TypeError("Function expected"); return f; }
            var kind = contextIn.kind, key = kind === "getter" ? "get" : kind === "setter" ? "set" : "value";
            var target = !descriptorIn && ctor ? contextIn["static"] ? ctor : ctor.prototype : null;
            var descriptor = descriptorIn || (target ? Object.getOwnPropertyDescriptor(target, contextIn.name) : {});
            var _, done = false;
            for (var i = decorators.length - 1; i >= 0; i--) {
                var context = {};
                for (var p in contextIn) context[p] = p === "access" ? {} : contextIn[p];
                for (var p in contextIn.access) context.access[p] = contextIn.access[p];
                context.addInitializer = function (f) { if (done) throw new TypeError("Cannot add initializers after decoration has completed"); extraInitializers.push(accept(f || null)); };
                var result = (0, decorators[i])(kind === "accessor" ? { get: descriptor.get, set: descriptor.set } : descriptor[key], context);
                if (kind === "accessor") {
                    if (result === void 0) continue;
                    if (result === null || typeof result !== "object") throw new TypeError("Object expected");
                    if (_ = accept(result.get)) descriptor.get = _;
                    if (_ = accept(result.set)) descriptor.set = _;
                    if (_ = accept(result.init)) initializers.unshift(_);
                }
                else if (_ = accept(result)) {
                    if (kind === "field") initializers.unshift(_);
                    else descriptor[key] = _;
                }
            }
            if (target) Object.defineProperty(target, contextIn.name, descriptor);
            done = true;
        };
        var __setFunctionName = (this && this.__setFunctionName) || function (f, name, prefix) {
            if (typeof name === "symbol") name = name.description ? "[".concat(name.description, "]") : "";
            return Object.defineProperty(f, "name", { configurable: true, value: prefix ? "".concat(prefix, " ", name) : name });
        };
        var __classPrivateFieldIn = (this && this.__classPrivateFieldIn) || function(state, receiver) {
            if (receiver === null || (typeof receiver !== "object" && typeof receiver !== "function")) throw new TypeError("Cannot use 'in' operator on non-object");
            return typeof state === "function" ? receiver === state : state.has(receiver);
        };
        var __classPrivateFieldGet = (this && this.__classPrivateFieldGet) || function (receiver, state, kind, f) {
            if (kind === "a" && !f) throw new TypeError("Private accessor was defined without a getter");
            if (typeof state === "function" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError("Cannot read private member from an object whose class did not declare it");
            return kind === "m" ? f : kind === "a" ? f.call(receiver) : f ? f.value : state.get(receiver);
        };
        var __classPrivateFieldSet = (this && this.__classPrivateFieldSet) || function (receiver, state, value, kind, f) {
            if (kind === "m") throw new TypeError("Private method is not writable");
            if (kind === "a" && !f) throw new TypeError("Private accessor was defined without a setter");
            if (typeof state === "function" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError("Cannot write private member to an object whose class did not declare it");
            return (kind === "a" ? f.call(receiver, value) : f ? f.value = value : state.set(receiver, value)), value;
        };
        let C = (() => {
            var _C_method_get, _C_x_get, _C_x_set, _C_y, _C_z_accessor_storage, _C_z_get, _C_z_set;
            let _classDecorators = [dec, dec];
            let _classDescriptor;
            let _classExtraInitializers = [];
            let _classThis;
            let _staticExtraInitializers = [];
            let _instanceExtraInitializers = [];
            let _static_private_method_decorators;
            let _static_private_method_descriptor;
            let _static_private_get_x_decorators;
            let _static_private_get_x_descriptor;
            let _static_private_set_x_decorators;
            let _static_private_set_x_descriptor;
            let _static_private_y_decorators;
            let _static_private_y_initializers = [];
            let _static_private_y_extraInitializers = [];
            let _static_private_z_decorators;
            let _static_private_z_initializers = [];
            let _static_private_z_extraInitializers = [];
            let _static_private_z_descriptor;
            let _method_decorators;
            let _get_x_decorators;
            let _set_x_decorators;
            let _y_decorators;
            let _y_initializers = [];
            let _y_extraInitializers = [];
            let _z_decorators;
            let _z_initializers = [];
            let _z_extraInitializers = [];
            var C = class {
                static { _classThis = this; }
                static { __setFunctionName(this, "C"); }
                static { _C_method_get = function _C_method_get() { return _static_private_method_descriptor.value; }, _C_x_get = function _C_x_get() { return _static_private_get_x_descriptor.get.call(this); }, _C_x_set = function _C_x_set(value) { return _static_private_set_x_descriptor.set.call(this, value); }, _C_z_get = function _C_z_get() { return _static_private_z_descriptor.get.call(this); }, _C_z_set = function _C_z_set(value) { return _static_private_z_descriptor.set.call(this, value); }; }
                static {
                    const _metadata = typeof Symbol === "function" && Symbol.metadata ? Object.create(null) : void 0;
                    _method_decorators = [dec, dec];
                    _get_x_decorators = [dec, dec];
                    _set_x_decorators = [dec, dec];
                    _y_decorators = [dec, dec];
                    _z_decorators = [dec, dec];
                    _static_private_method_decorators = [dec, dec];
                    _static_private_get_x_decorators = [dec, dec];
                    _static_private_set_x_decorators = [dec, dec];
                    _static_private_y_decorators = [dec, dec];
                    _static_private_z_decorators = [dec, dec];
                    __esDecorate(this, _static_private_method_descriptor = { value: __setFunctionName(function () { }, "#method") }, _static_private_method_decorators, { kind: "method", name: "#method", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "a", _C_method_get) }, metadata: _metadata }, null, _staticExtraInitializers);
                    __esDecorate(this, _static_private_get_x_descriptor = { get: __setFunctionName(function () { return 1; }, "#x", "get") }, _static_private_get_x_decorators, { kind: "getter", name: "#x", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "a", _C_x_get) }, metadata: _metadata }, null, _staticExtraInitializers);
                    __esDecorate(this, _static_private_set_x_descriptor = { set: __setFunctionName(function (value) { }, "#x", "set") }, _static_private_set_x_decorators, { kind: "setter", name: "#x", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), set: (obj, value) => { __classPrivateFieldSet(obj, _classThis, value, "a", _C_x_set); } }, metadata: _metadata }, null, _staticExtraInitializers);
                    __esDecorate(this, _static_private_z_descriptor = { get: __setFunctionName(function () { return __classPrivateFieldGet(this, _classThis, "f", _C_z_accessor_storage); }, "#z", "get"), set: __setFunctionName(function (value) { __classPrivateFieldSet(this, _classThis, value, "f", _C_z_accessor_storage); }, "#z", "set") }, _static_private_z_decorators, { kind: "accessor", name: "#z", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "a", _C_z_get), set: (obj, value) => { __classPrivateFieldSet(obj, _classThis, value, "a", _C_z_set); } }, metadata: _metadata }, _static_private_z_initializers, _static_private_z_extraInitializers);
                    __esDecorate(this, null, _method_decorators, { kind: "method", name: "method", static: false, private: false, access: { has: obj => "method" in obj, get: obj => obj.method }, metadata: _metadata }, null, _instanceExtraInitializers);
                    __esDecorate(this, null, _get_x_decorators, { kind: "getter", name: "x", static: false, private: false, access: { has: obj => "x" in obj, get: obj => obj.x }, metadata: _metadata }, null, _instanceExtraInitializers);
                    __esDecorate(this, null, _set_x_decorators, { kind: "setter", name: "x", static: false, private: false, access: { has: obj => "x" in obj, set: (obj, value) => { obj.x = value; } }, metadata: _metadata }, null, _instanceExtraInitializers);
                    __esDecorate(this, null, _z_decorators, { kind: "accessor", name: "z", static: false, private: false, access: { has: obj => "z" in obj, get: obj => obj.z, set: (obj, value) => { obj.z = value; } }, metadata: _metadata }, _z_initializers, _z_extraInitializers);
                    __esDecorate(null, null, _static_private_y_decorators, { kind: "field", name: "#y", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "f", _C_y), set: (obj, value) => { __classPrivateFieldSet(obj, _classThis, value, "f", _C_y); } }, metadata: _metadata }, _static_private_y_initializers, _static_private_y_extraInitializers);
                    __esDecorate(null, null, _y_decorators, { kind: "field", name: "y", static: false, private: false, access: { has: obj => "y" in obj, get: obj => obj.y, set: (obj, value) => { obj.y = value; } }, metadata: _metadata }, _y_initializers, _y_extraInitializers);
                    __esDecorate(null, _classDescriptor = { value: _classThis }, _classDecorators, { kind: "class", name: _classThis.name, metadata: _metadata }, null, _classExtraInitializers);
                    C = _classThis = _classDescriptor.value;
                    if (_metadata) Object.defineProperty(_classThis, Symbol.metadata, { enumerable: true, configurable: true, writable: true, value: _metadata });
                }
                method() { }
                get x() { return 1; }
                set x(value) { }
                y = (__runInitializers(this, _instanceExtraInitializers), __runInitializers(this, _y_initializers, 1));
                #z_1_accessor_storage = (__runInitializers(this, _y_extraInitializers), __runInitializers(this, _z_initializers, 1));
                get z() { return this.#z_1_accessor_storage; }
                set z(value) { this.#z_1_accessor_storage = value; }
                static {
                    _C_y = { value: (__runInitializers(_classThis, _staticExtraInitializers), __runInitializers(_classThis, _static_private_y_initializers, 1)) };
                }
                static {
                    _C_z_accessor_storage = { value: (__runInitializers(_classThis, _static_private_y_extraInitializers), __runInitializers(_classThis, _static_private_z_initializers, 1)) };
                }
                constructor() {
                    __runInitializers(this, _z_extraInitializers);
                }
                static {
                    __runInitializers(_classThis, _static_private_z_extraInitializers);
                    __runInitializers(_classThis, _classExtraInitializers);
                }
            };
            return C = _classThis;
        })();
        //# sourceMappingURL=esDecorators-classDeclaration-sourceMap.js.map
        """;

    private const string Es2022Map = """
        {"version":3,"file":"esDecorators-classDeclaration-sourceMap.js","sourceRoot":"","sources":["esDecorators-classDeclaration-sourceMap.ts"],"names":[],"mappings":";;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;IAIM,CAAC;;4BAFN,GAAG,EACH,GAAG;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;kCAEC,GAAG,EACH,GAAG;iCAGH,GAAG,EACH,GAAG;iCAGH,GAAG,EACH,GAAG;6BAGH,GAAG,EACH,GAAG;6BAGH,GAAG,EACH,GAAG;iDAGH,GAAG,EACH,GAAG;gDAGH,GAAG,EACH,GAAG;gDAGH,GAAG,EACH,GAAG;4CAGH,GAAG,EACH,GAAG;4CAGH,GAAG,EACH,GAAG;YAfJ,yDAAA,yBAAA,cAAkB,CAAC,YAAA,uSAAA;YAInB,wDAAA,uBAAA,cAAkB,OAAO,CAAC,CAAC,CAAC,CAAC,cAAA,4RAAA;YAI7B,wDAAA,uBAAA,UAAc,KAAa,IAAI,CAAC,cAAA,iTAAA;YAQhC,oDAAA,uBAAA,4FAAuB,cAAA,EAAvB,uBAAA,iGAAuB,cAAA,wZAAA;YApCvB,qKAAA,MAAM,6DAAK;YAIX,0JAAI,CAAC,6DAAgB;YAIrB,qKAAI,CAAC,wEAAmB;YAQxB,wJAAS,CAAC,6BAAD,CAAC,6EAAK;YAgBf,kaAAc;YApBd,qJAAA,CAAC,6BAAD,CAAC,6EAAK;YAfV,6KAwCC;;;;QArCG,MAAM,KAAI,CAAC;QAIX,IAAI,CAAC,KAAK,OAAO,CAAC,CAAC,CAAC,CAAC;QAIrB,IAAI,CAAC,CAAC,KAAa,IAAI,CAAC;QAIxB,CAAC,IAfC,mDAAC,2CAeC,CAAC,GAAC;QAIN,iHAAa,CAAC,GAAC;QAAf,IAAS,CAAC,yCAAK;QAAf,IAAS,CAAC,+CAAK;;YAgBR,iBAnCL,uDAAC,gEAmCS,CAAC,IAAJ,CAAK;;;YAIE,oKAAK,CAAC,IAAJ,CAAK;;;;;;;YAvCrB,uDAAC"}
        """;

    private const string Es2015JavaScript = """
        "use strict";
        var __runInitializers = (this && this.__runInitializers) || function (thisArg, initializers, value) {
            var useValue = arguments.length > 2;
            for (var i = 0; i < initializers.length; i++) {
                value = useValue ? initializers[i].call(thisArg, value) : initializers[i].call(thisArg);
            }
            return useValue ? value : void 0;
        };
        var __esDecorate = (this && this.__esDecorate) || function (ctor, descriptorIn, decorators, contextIn, initializers, extraInitializers) {
            function accept(f) { if (f !== void 0 && typeof f !== "function") throw new TypeError("Function expected"); return f; }
            var kind = contextIn.kind, key = kind === "getter" ? "get" : kind === "setter" ? "set" : "value";
            var target = !descriptorIn && ctor ? contextIn["static"] ? ctor : ctor.prototype : null;
            var descriptor = descriptorIn || (target ? Object.getOwnPropertyDescriptor(target, contextIn.name) : {});
            var _, done = false;
            for (var i = decorators.length - 1; i >= 0; i--) {
                var context = {};
                for (var p in contextIn) context[p] = p === "access" ? {} : contextIn[p];
                for (var p in contextIn.access) context.access[p] = contextIn.access[p];
                context.addInitializer = function (f) { if (done) throw new TypeError("Cannot add initializers after decoration has completed"); extraInitializers.push(accept(f || null)); };
                var result = (0, decorators[i])(kind === "accessor" ? { get: descriptor.get, set: descriptor.set } : descriptor[key], context);
                if (kind === "accessor") {
                    if (result === void 0) continue;
                    if (result === null || typeof result !== "object") throw new TypeError("Object expected");
                    if (_ = accept(result.get)) descriptor.get = _;
                    if (_ = accept(result.set)) descriptor.set = _;
                    if (_ = accept(result.init)) initializers.unshift(_);
                }
                else if (_ = accept(result)) {
                    if (kind === "field") initializers.unshift(_);
                    else descriptor[key] = _;
                }
            }
            if (target) Object.defineProperty(target, contextIn.name, descriptor);
            done = true;
        };
        var __setFunctionName = (this && this.__setFunctionName) || function (f, name, prefix) {
            if (typeof name === "symbol") name = name.description ? "[".concat(name.description, "]") : "";
            return Object.defineProperty(f, "name", { configurable: true, value: prefix ? "".concat(prefix, " ", name) : name });
        };
        var __classPrivateFieldGet = (this && this.__classPrivateFieldGet) || function (receiver, state, kind, f) {
            if (kind === "a" && !f) throw new TypeError("Private accessor was defined without a getter");
            if (typeof state === "function" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError("Cannot read private member from an object whose class did not declare it");
            return kind === "m" ? f : kind === "a" ? f.call(receiver) : f ? f.value : state.get(receiver);
        };
        var __classPrivateFieldSet = (this && this.__classPrivateFieldSet) || function (receiver, state, value, kind, f) {
            if (kind === "m") throw new TypeError("Private method is not writable");
            if (kind === "a" && !f) throw new TypeError("Private accessor was defined without a setter");
            if (typeof state === "function" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError("Cannot write private member to an object whose class did not declare it");
            return (kind === "a" ? f.call(receiver, value) : f ? f.value = value : state.set(receiver, value)), value;
        };
        var __classPrivateFieldIn = (this && this.__classPrivateFieldIn) || function(state, receiver) {
            if (receiver === null || (typeof receiver !== "object" && typeof receiver !== "function")) throw new TypeError("Cannot use 'in' operator on non-object");
            return typeof state === "function" ? receiver === state : state.has(receiver);
        };
        let C = (() => {
            var _C_method_get, _C_x_get, _C_x_set, _C_y, _C_z_accessor_storage, _C_z_get, _C_z_set, _C_z_1_accessor_storage;
            let _classDecorators = [dec, dec];
            let _classDescriptor;
            let _classExtraInitializers = [];
            let _classThis;
            let _staticExtraInitializers = [];
            let _instanceExtraInitializers = [];
            let _static_private_method_decorators;
            let _static_private_method_descriptor;
            let _static_private_get_x_decorators;
            let _static_private_get_x_descriptor;
            let _static_private_set_x_decorators;
            let _static_private_set_x_descriptor;
            let _static_private_y_decorators;
            let _static_private_y_initializers = [];
            let _static_private_y_extraInitializers = [];
            let _static_private_z_decorators;
            let _static_private_z_initializers = [];
            let _static_private_z_extraInitializers = [];
            let _static_private_z_descriptor;
            let _method_decorators;
            let _get_x_decorators;
            let _set_x_decorators;
            let _y_decorators;
            let _y_initializers = [];
            let _y_extraInitializers = [];
            let _z_decorators;
            let _z_initializers = [];
            let _z_extraInitializers = [];
            var C = _classThis = class {
                method() { }
                get x() { return 1; }
                set x(value) { }
                get z() { return __classPrivateFieldGet(this, _C_z_1_accessor_storage, "f"); }
                set z(value) { __classPrivateFieldSet(this, _C_z_1_accessor_storage, value, "f"); }
                constructor() {
                    this.y = (__runInitializers(this, _instanceExtraInitializers), __runInitializers(this, _y_initializers, 1));
                    _C_z_1_accessor_storage.set(this, (__runInitializers(this, _y_extraInitializers), __runInitializers(this, _z_initializers, 1)));
                    __runInitializers(this, _z_extraInitializers);
                }
            };
            _C_z_1_accessor_storage = new WeakMap();
            _C_method_get = function _C_method_get() { return _static_private_method_descriptor.value; };
            _C_x_get = function _C_x_get() { return _static_private_get_x_descriptor.get.call(this); };
            _C_x_set = function _C_x_set(value) { return _static_private_set_x_descriptor.set.call(this, value); };
            _C_z_get = function _C_z_get() { return _static_private_z_descriptor.get.call(this); };
            _C_z_set = function _C_z_set(value) { return _static_private_z_descriptor.set.call(this, value); };
            __setFunctionName(_classThis, "C");
            (() => {
                const _metadata = typeof Symbol === "function" && Symbol.metadata ? Object.create(null) : void 0;
                _method_decorators = [dec, dec];
                _get_x_decorators = [dec, dec];
                _set_x_decorators = [dec, dec];
                _y_decorators = [dec, dec];
                _z_decorators = [dec, dec];
                _static_private_method_decorators = [dec, dec];
                _static_private_get_x_decorators = [dec, dec];
                _static_private_set_x_decorators = [dec, dec];
                _static_private_y_decorators = [dec, dec];
                _static_private_z_decorators = [dec, dec];
                __esDecorate(_classThis, _static_private_method_descriptor = { value: __setFunctionName(function () { }, "#method") }, _static_private_method_decorators, { kind: "method", name: "#method", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "a", _C_method_get) }, metadata: _metadata }, null, _staticExtraInitializers);
                __esDecorate(_classThis, _static_private_get_x_descriptor = { get: __setFunctionName(function () { return 1; }, "#x", "get") }, _static_private_get_x_decorators, { kind: "getter", name: "#x", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "a", _C_x_get) }, metadata: _metadata }, null, _staticExtraInitializers);
                __esDecorate(_classThis, _static_private_set_x_descriptor = { set: __setFunctionName(function (value) { }, "#x", "set") }, _static_private_set_x_decorators, { kind: "setter", name: "#x", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), set: (obj, value) => { __classPrivateFieldSet(obj, _classThis, value, "a", _C_x_set); } }, metadata: _metadata }, null, _staticExtraInitializers);
                __esDecorate(_classThis, _static_private_z_descriptor = { get: __setFunctionName(function () { return __classPrivateFieldGet(_classThis, _classThis, "f", _C_z_accessor_storage); }, "#z", "get"), set: __setFunctionName(function (value) { __classPrivateFieldSet(_classThis, _classThis, value, "f", _C_z_accessor_storage); }, "#z", "set") }, _static_private_z_decorators, { kind: "accessor", name: "#z", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "a", _C_z_get), set: (obj, value) => { __classPrivateFieldSet(obj, _classThis, value, "a", _C_z_set); } }, metadata: _metadata }, _static_private_z_initializers, _static_private_z_extraInitializers);
                __esDecorate(_classThis, null, _method_decorators, { kind: "method", name: "method", static: false, private: false, access: { has: obj => "method" in obj, get: obj => obj.method }, metadata: _metadata }, null, _instanceExtraInitializers);
                __esDecorate(_classThis, null, _get_x_decorators, { kind: "getter", name: "x", static: false, private: false, access: { has: obj => "x" in obj, get: obj => obj.x }, metadata: _metadata }, null, _instanceExtraInitializers);
                __esDecorate(_classThis, null, _set_x_decorators, { kind: "setter", name: "x", static: false, private: false, access: { has: obj => "x" in obj, set: (obj, value) => { obj.x = value; } }, metadata: _metadata }, null, _instanceExtraInitializers);
                __esDecorate(_classThis, null, _z_decorators, { kind: "accessor", name: "z", static: false, private: false, access: { has: obj => "z" in obj, get: obj => obj.z, set: (obj, value) => { obj.z = value; } }, metadata: _metadata }, _z_initializers, _z_extraInitializers);
                __esDecorate(null, null, _static_private_y_decorators, { kind: "field", name: "#y", static: true, private: true, access: { has: obj => __classPrivateFieldIn(_classThis, obj), get: obj => __classPrivateFieldGet(obj, _classThis, "f", _C_y), set: (obj, value) => { __classPrivateFieldSet(obj, _classThis, value, "f", _C_y); } }, metadata: _metadata }, _static_private_y_initializers, _static_private_y_extraInitializers);
                __esDecorate(null, null, _y_decorators, { kind: "field", name: "y", static: false, private: false, access: { has: obj => "y" in obj, get: obj => obj.y, set: (obj, value) => { obj.y = value; } }, metadata: _metadata }, _y_initializers, _y_extraInitializers);
                __esDecorate(null, _classDescriptor = { value: _classThis }, _classDecorators, { kind: "class", name: _classThis.name, metadata: _metadata }, null, _classExtraInitializers);
                C = _classThis = _classDescriptor.value;
                if (_metadata) Object.defineProperty(_classThis, Symbol.metadata, { enumerable: true, configurable: true, writable: true, value: _metadata });
            })();
            _C_y = { value: (__runInitializers(_classThis, _staticExtraInitializers), __runInitializers(_classThis, _static_private_y_initializers, 1)) };
            _C_z_accessor_storage = { value: (__runInitializers(_classThis, _static_private_y_extraInitializers), __runInitializers(_classThis, _static_private_z_initializers, 1)) };
            (() => {
                __runInitializers(_classThis, _static_private_z_extraInitializers);
                __runInitializers(_classThis, _classExtraInitializers);
            })();
            return C = _classThis;
        })();
        //# sourceMappingURL=esDecorators-classDeclaration-sourceMap.js.map
        """;

    private const string Es2015Map = """
        {"version":3,"file":"esDecorators-classDeclaration-sourceMap.js","sourceRoot":"","sources":["esDecorators-classDeclaration-sourceMap.ts"],"names":[],"mappings":";;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;IAIM,CAAC;;4BAFN,GAAG,EACH,GAAG;;;;;;;;;;;;;;;;;;;;;;;;;;;;;QAIA,MAAM,KAAI,CAAC;QAIX,IAAI,CAAC,KAAK,OAAO,CAAC,CAAC,CAAC,CAAC;QAIrB,IAAI,CAAC,CAAC,KAAa,IAAI,CAAC;QAQxB,IAAS,CAAC,yEAAK;QAAf,IAAS,CAAC,8EAAK;;YAJf,MAAC,IAfC,mDAAC,2CAeC,CAAC,GAAC;YAIG,2HAAI,CAAC,IAAC;;;;;;;;;;;;;8BAlBd,GAAG,EACH,GAAG;6BAGH,GAAG,EACH,GAAG;6BAGH,GAAG,EACH,GAAG;yBAGH,GAAG,EACH,GAAG;yBAGH,GAAG,EACH,GAAG;6CAGH,GAAG,EACH,GAAG;4CAGH,GAAG,EACH,GAAG;4CAGH,GAAG,EACH,GAAG;wCAGH,GAAG,EACH,GAAG;wCAGH,GAAG,EACH,GAAG;QAfJ,+DAAA,yBAAA,cAAkB,CAAC,YAAA,uSAAA;QAInB,8DAAA,uBAAA,cAAkB,OAAO,CAAC,CAAC,CAAC,CAAC,cAAA,4RAAA;QAI7B,8DAAA,uBAAA,UAAc,KAAa,IAAI,CAAC,cAAA,iTAAA;QAQhC,0DAAA,uBAAA,kGAAuB,cAAA,EAAvB,uBAAA,uGAAuB,cAAA,wZAAA;QApCvB,2KAAA,MAAM,6DAAK;QAIX,gKAAI,CAAC,6DAAgB;QAIrB,2KAAI,CAAC,wEAAmB;QAQxB,8JAAS,CAAC,6BAAD,CAAC,6EAAK;QAgBf,kaAAc;QApBd,qJAAA,CAAC,6BAAD,CAAC,6EAAK;QAfV,6KAwCC;;;;IALU,iBAnCL,uDAAC,gEAmCS,CAAC,IAAJ,CAAK;IAIE,oKAAK,CAAC,IAAJ,CAAK;;;QAvCrB,uDAAC"}
        """;

    [Theory]
    [InlineData("esnext")]
    [InlineData("es2022")]
    [InlineData("es2015")]
    public void SourceMapDeclarationMapTargetsMatchPinnedOracle(string target)
    {
        var (expectedJavaScript, expectedMap) = target switch
        {
            "esnext" => (EsNextJavaScript, EsNextMap),
            "es2022" => (Es2022JavaScript, Es2022Map),
            "es2015" => (Es2015JavaScript, Es2015Map),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString(Source, "esDecorators-classDeclaration-sourceMap.ts"),
            diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).EmitWithSourceMap(
            file,
            "esDecorators-classDeclaration-sourceMap.js",
            "esDecorators-classDeclaration-sourceMap.ts");
        Assert.Equal(expectedJavaScript, result.JavaScript);
        Assert.Equal(expectedMap, result.SourceMap);
    }

    [Fact]
    public void ClassOnlyStandardDecoratorsUseOracleHelperOrder()
    {
        const string source = "declare var dec: any;\n@dec\nclass C {}\n";
        var output = Emit(source, "es2022");
        Assert.Contains("var __esDecorate =", output);
        Assert.DoesNotContain("__setFunctionName", output);
        Assert.Contains("__runInitializers(_classThis, _classExtraInitializers);", output);
    }

    [Fact]
    public void ExperimentalDecoratorsStillUseLegacyHelpers()
    {
        const string source = "@sealed\nclass C { @log m() {} }\n";
        var output = Emit(source, "es2022", experimentalDecorators: true);
        Assert.Contains("var __decorate =", output);
        Assert.DoesNotContain("__esDecorate", output);
        Assert.Contains("C = __decorate([", output);
    }

    [Fact]
    public void LowersExtendsAccessDecoratorsAndAnonymousClassExpressions()
    {
        const string extendsSource = "declare var dec: any; declare class B {}\n@foo.bar\n@dec class C extends B { @dec m() {} }\n";
        var extendsOutput = Emit(extendsSource, "es2015");
        Assert.Contains("let _classSuper = B;", extendsOutput);
        Assert.Contains("var C = _classThis = class extends _classSuper {", extendsOutput);
        Assert.Contains("(_a = foo).bar.bind(_a)", extendsOutput);

        const string classExpressionSource = "declare var dec: any;\nconst X = @dec class { @dec m() {} };\n";
        var classExpressionOutput = Emit(classExpressionSource, "es2022");
        Assert.Contains("var class_1 = class {", classExpressionOutput);
        Assert.Contains("static { __setFunctionName(_classThis, \"X\"); }", classExpressionOutput);
    }

    [Fact]
    public void PreservesDecoratorParenthesesSuperBindingsAndDetachedComments()
    {
        const string source = """
            // https://github.com/microsoft/TypeScript/issues/53752

            declare class DecoratorProvider {
                decorate<T>(this: DecoratorProvider, v: T, ctx: DecoratorContext): T;
            }

            declare const instance: DecoratorProvider;

            class C {
                @instance.decorate
                method1() {}

                @(instance["decorate"])
                method2() {}

                // even in parens
                @((instance.decorate))
                method3() {}
            }

            class D extends DecoratorProvider {
                m() {
                    class C {
                        @(super.decorate)
                        method1() {}
                    }
                }
            }
            """;

        var output = Emit(source, "es2022");
        Assert.StartsWith("\"use strict\";\n// https://github.com/microsoft/TypeScript/issues/53752\nvar __runInitializers =", output);
        Assert.Contains("_method2_decorators = [((_b = instance)[\"decorate\"].bind(_b))];", output);
        Assert.Contains("_method3_decorators = [(((_c = instance).decorate.bind(_c)))];", output);
        Assert.Contains("// even in parens", output);
        Assert.Contains("let _outerThis = this;", output);
        Assert.Contains("_method1_decorators = [(super.decorate.bind(_outerThis))];", output);
    }

    [Fact]
    public void EvaluatesMemberDecoratorsWithOuterThisAndComputedFieldsInOrder()
    {
        const string source = """
            declare var dec: any;
            declare var f: any;

            @dec(this)
            class B {
                // @ts-ignore
                [f(this)] = 1;

                @dec(this)
                b = 2;

                // @ts-ignore
                [f(this)] = 3;
            }

            @dec(this)
            class C {
                #a = 1;

                @dec(this, (x: C) => x.#a)
                b = 2;
            }
            """;

        var es2022 = Emit(source, "es2022");
        Assert.Contains("[(_b_decorators = [dec(this)], f(this))] = (__runInitializers(this, _b_extraInitializers), 3);", es2022);
        Assert.Contains("_b_decorators = [dec(_outerThis, (x) => x.#a)];", es2022);
        var thisParameterOutput = Emit("function f(this: any, ...args: any[]) { return args; }", "es2022");
        Assert.Contains("function f(...args) {", thisParameterOutput);
        Assert.DoesNotContain("function f(this", thisParameterOutput);

        var es2015 = Emit(source, "es2015");
        Assert.Contains("_b = (_b_decorators = [dec(this)], f(this));", es2015);
        Assert.Contains("this[_b] = (__runInitializers(this, _b_extraInitializers), 3);", es2015);
        Assert.Contains("_b_decorators = [dec(_outerThis, (x) => __classPrivateFieldGet(x, _C_a, \"f\"))];", es2015);
    }

    [Fact]
    public void LowersDecoratedStaticPrivateFieldsAndStaticBlocks()
    {
        const string source = """
            declare let dec: any;

            class C {
                @dec static #field1 = 0;
            }

            @dec
            class D {
                static #field1 = 0;
                static {
                    this.#field1;
                    this.#field1 = 1;
                }
            }
            """;

        var es2022 = Emit(source, "es2022");
        Assert.Contains("static #field1 = __runInitializers(this, _static_private_field1_initializers, 0);", es2022);
        Assert.Contains("access: { has: obj => #field1 in obj, get: obj => obj.#field1, set: (obj, value) => { obj.#field1 = value; } }", es2022);
        Assert.DoesNotContain("var _C_field1", es2022);
        Assert.Contains("_D_field1 = { value: 0 };", es2022);
        Assert.Contains("__classPrivateFieldGet(_classThis, _classThis, \"f\", _D_field1);", es2022);
        Assert.Contains("__classPrivateFieldSet(_classThis, _classThis, 1, \"f\", _D_field1);", es2022);

        var es2015 = Emit(source, "es2015");
        Assert.Contains("_C_field1 = { value: __runInitializers(_a, _static_private_field1_initializers, 0) },", es2015);
        Assert.Contains("__classPrivateFieldGet(_classThis, _classThis, \"f\", _D_field1);", es2015);
        Assert.Contains("__classPrivateFieldSet(_classThis, _classThis, 1, \"f\", _D_field1);", es2015);
    }

    [Fact]
    public void RewritesStaticBlockSuperCallsForDecoratedDerivedClasses()
    {
        const string source = """
            declare var dec: any;

            declare class Base {
                static method(...args: any[]): void;
            }

            const method = "method";

            @dec
            class C extends Base {
                static {
                    super.method();
                    super["method"]();
                    super[method]();

                    super.method``;
                    super["method"]``;
                    super[method]``;
                }
            }
            """;

        var es2022 = Emit(source, "es2022");
        Assert.Contains("Reflect.get(_classSuper, \"method\", _classThis).call(_classThis);", es2022);
        Assert.Contains("Reflect.get(_classSuper, method, _classThis).call(_classThis);", es2022);
        Assert.Contains("Reflect.get(_classSuper, \"method\", _classThis).bind(_classThis) ``;", es2022);
        Assert.DoesNotContain("super.method();", es2022);
    }

    [Fact]
    public void PreservesClassExpressionAndDecoratorComments()
    {
        const string source = """
            declare var dec: any;

            /*1*/
            (
            /*2*/
            @dec
            /*3*/
            @dec
            /*4*/
            class C {
                /*5*/
                @dec
                /*6*/
                method() {}
            }
            );
            """;

        Assert.Equal("""
            "use strict";
            /*1*/
            (
            /*2*/
            @dec
            /*3*/
            @dec
            /*4*/
            class C {
                /*5*/
                @dec
                /*6*/
                method() { }
            });

            """, Emit(source, "esnext"));

        const string decoratorComment = """
            declare var dec: any;
            class C {
                @dec("Yadda", /*bound*/ true)
                m() {}
            }
            """;
        Assert.Contains("@dec(\"Yadda\", /*bound*/ true)", Emit(decoratorComment, "esnext"));
    }

    [Fact]
    public void SuppressesRuntimeHelpersWhenNoEmitHelpersIsEnabled()
    {
        const string source = """
            declare var dec: any;
            @dec
            class C {}
            """;
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2015") { NoEmitHelpers = true })
            .Emit(file);

        Assert.DoesNotContain("var __esDecorate", output);
        Assert.DoesNotContain("var __runInitializers", output);
        Assert.Contains("dec", output);
    }

    [Fact]
    public void DropsRedundantAssertionParenthesesAroundMemberBase()
    {
        const string source = """
            declare var x: any;
            function f() { return (this as any)[x]; }
            """;

        var output = Emit(source, "esnext");

        Assert.Contains("return this[x];", output);
        Assert.DoesNotContain("(this)[x]", output);
    }

    private static string Emit(string text, string target, bool experimentalDecorators = false)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target) { ExperimentalDecorators = experimentalDecorators };
        return new JavaScriptEmitter(options).Emit(file);
    }
}

