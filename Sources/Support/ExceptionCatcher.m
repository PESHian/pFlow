#import "ExceptionCatcher.h"

NSError *_Nullable PFlowRunCatchingExceptions(NS_NOESCAPE void (^block)(void)) {
    NSError *failure = nil;
    @try { block(); }
    @catch (NSException *raised) {
        NSDictionary *details = @{
            @"ExceptionName": raised.name,
            NSLocalizedDescriptionKey: raised.reason ?: raised.name
        };
        failure = [[NSError alloc] initWithDomain:@"com.pesh.pflow.AudioException" code:1 userInfo:details];
    }
    return failure;
}
